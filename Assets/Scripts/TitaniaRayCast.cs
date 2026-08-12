using System;
using Dynamics;
using Titania;
using Unity.Mathematics;
using UnityEngine;
using Voxelis;
using VoxelisX;

namespace DefaultNamespace
{
    public enum VoxelInteractionTool
    {
        BreakPlace,
        FreezeMove,
        Spark
    }

    public class TitaniaRayCast : VoxelRayCast
    {
        [Header("Voxel Interaction")]
        [SerializeField] private VoxelInteractionTool interactionTool = VoxelInteractionTool.BreakPlace;

        [Tooltip("Optional authoring convenience: the main world entity. On Start its VoxelEntity.IsProtected " +
                 "flag is set true, which is what actually protects it (and persists through save/load). " +
                 "Protection is keyed by the per-entity flag, not this reference, so it survives a /load.")]
        [SerializeField] private VoxelEntity protectedWorldEntity;

        [Tooltip("Closest distance at which a grabbed voxel body can be held.")]
        [SerializeField, Min(0.0f)] private float minimumDragDistance = 1.0f;

        [Tooltip("Farthest distance at which a grabbed voxel body can be held.")]
        [SerializeField, Min(0.0f)] private float maximumDragDistance = 40.0f;

        [Tooltip("Acceleration toward the held point per unit of positional error.")]
        [SerializeField, Min(0.0f)] private float dragSpring = 80.0f;

        [Tooltip("Acceleration opposing motion at the grabbed point.")]
        [SerializeField, Min(0.0f)] private float dragDamping = 18.0f;

        [Tooltip("Caps drag acceleration to keep the physics solver stable.")]
        [SerializeField, Min(0.0f)] private float maximumDragAcceleration = 250.0f;

        private VoxelBody draggedBody;
        private VoxelEntity draggedEntity;
        private bool draggedBodyWasStatic;
        private Vector3 dragAnchorLocal;
        private float dragDistance;

        public VoxelInteractionTool InteractionTool => interactionTool;
        public bool IsDragging => draggedBody != null;

        /// <summary>
        /// Raised when the BreakPlace pick (middle mouse) reads a voxel. Listeners (e.g. the hand
        /// inventory) decide what to do with it — the tool itself no longer owns block selection.
        /// </summary>
        public event Action<Block> BlockPicked;

        private void Start()
        {
            // Seed the persistent per-entity flag from the (optional) scene reference. After this,
            // protection is driven entirely by VoxelEntity.IsProtected, which is saved into the .vxw
            // and restored on load — so the protected world stays protected across a save/load cycle
            // even though loading spawns brand-new GameObjects that this reference can't point at.
            if (protectedWorldEntity != null)
            {
                protectedWorldEntity.IsProtected = true;
            }
        }

        private void Update()
        {
            if (DevConsole.IsOpen)
            {
                EndDrag(); // don't keep dragging while the console has focus
                return;
            }

            if (draggedBody == null)
            {
                return;
            }

            if (!Input.GetMouseButton(1))
            {
                EndDrag();
                return;
            }

            ApplyDragForce();
        }

        private void OnDisable()
        {
            EndDrag();
        }

        public void SelectInteractionTool(VoxelInteractionTool tool)
        {
            if (interactionTool == tool)
            {
                return;
            }

            EndDrag();
            interactionTool = tool;
        }

        protected override void HandleLeftClick()
        {
            if (DevConsole.IsOpen)
            {
                return;
            }

            if (interactionTool == VoxelInteractionTool.FreezeMove)
            {
                ToggleFreeze(hitTarget);
                return;
            }

            if (interactionTool == VoxelInteractionTool.Spark)
            {
                SparkBlock();
                return;
            }

            hitTarget.SetBlock(hit, Block.Empty);
        }

        protected override void HandleRightClick()
        {
            if (DevConsole.IsOpen)
            {
                return;
            }

            if (interactionTool == VoxelInteractionTool.FreezeMove)
            {
                BeginDrag(hitTarget);
                return;
            }

            if (interactionTool == VoxelInteractionTool.Spark)
            {
                SparkBlock();
                return;
            }

            int3 placePosition = hit + hitNormal;
            Block block = new Block(handblock);
            // Grass and PLANT (fern seed) carry per-voxel CA state; everything else is placed cleared.
            // Placing grass (re)seeds random GrowthPotential/Direction; placing PLANT seeds a fern that
            // then grows itself. Both are randomised so each placement varies.
            Meta meta;
            if (handblock == Blocks.GRASS.id)
            {
                meta = RandomGrassMeta();
            }
            else if (handblock == Blocks.PLANT.id)
            {
                meta = RandomFernSeedMeta();
            }
            else
            {
                meta = new Meta { data = 0 };
            }

            if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
            {
                VoxelEntity detachedEntity = CreateAlignedDetachedEntity(placePosition);
                detachedEntity.SetBlock(DetachedEntityBlockPosition, block);
                detachedEntity.SetMeta(DetachedEntityBlockPosition, meta);
                return;
            }

            hitTarget.SetBlock(placePosition, block);
            hitTarget.SetMeta(placePosition, meta);
        }

        // Detached single-voxel entities put their voxel at the centre of their first sector rather
        // than at local (0,0,0). The origin is a sector corner, where the voxel touches the corner of
        // eight sectors at once; sitting in the middle keeps the whole Moore neighbourhood inside one
        // allocated sector. The entity transform is offset to compensate, so the voxel still appears
        // exactly where it was placed.
        private static readonly int3 DetachedEntityBlockPosition =
            new int3(Sector.SECTOR_SIZE_IN_BLOCKS / 2);

        private VoxelEntity CreateAlignedDetachedEntity(int3 targetBlockPosition)
        {
            Transform targetTransform = hitTarget.transform;
            GameObject obj = new GameObject("Detached Voxel Block");
            obj.SetActive(false);
            Transform objTransform = obj.transform;

            objTransform.SetParent(targetTransform.parent, false);
            objTransform.localRotation = targetTransform.localRotation;
            objTransform.localScale = targetTransform.localScale;
            // Shift the origin back by the in-entity block position before transforming. Entity scale
            // is exactly 1 by engine contract, so this lands DetachedEntityBlockPosition in the new
            // entity's space on targetBlockPosition in the target's space.
            objTransform.position = targetTransform.TransformPoint(new Vector3(
                targetBlockPosition.x - DetachedEntityBlockPosition.x,
                targetBlockPosition.y - DetachedEntityBlockPosition.y,
                targetBlockPosition.z - DetachedEntityBlockPosition.z));

            var entity = obj.AddComponent<VoxelEntity>();
            obj.AddComponent<VoxelBody>();
            obj.SetActive(true);
            return entity;
        }

        // Fresh grass state for the Plants CA: random GrowthPotential 2..7 and GrowthDirection 1..9,
        // GrowFlower = 0, Growth = 0. Both are non-zero, so an initialised grass never reads as blank.
        private static Meta RandomGrassMeta()
        {
            int potential = UnityEngine.Random.Range(2, 8); // 2..7 inclusive
            int dir = UnityEngine.Random.Range(1, 10);      // 1..9 inclusive
            return new Meta { data = GrassMeta.Encode(potential, dir, false, false) };
        }

        // Fresh fern seed for the FernWorld CA: a stem tip with random height 7..11 and a random 3-bit
        // genome (seeds the per-node frond subset and length jitter). The fern then grows itself over ticks.
        private static Meta RandomFernSeedMeta()
        {
            int height = UnityEngine.Random.Range(7, 12); // 7..11 inclusive
            int genome = UnityEngine.Random.Range(0, 8);  // 0..7
            return new Meta { data = FernMeta.EncodeStemTip(height, 0, genome) };
        }

        private void ToggleFreeze(VoxelEntity entity)
        {
            if (!TryGetInteractiveBody(entity, out VoxelBody body))
            {
                return;
            }

            if (body == draggedBody)
            {
                EndDrag();
            }

            bool willBeStatic = !entity.IsStatic;
            if (!willBeStatic && IsProtectedWorld(entity))
            {
                Debug.Log("The protected world entity cannot be unfrozen.", entity);
                return;
            }

            if (willBeStatic)
            {
                StopBodyMotion(body);
            }

            entity.IsStatic = willBeStatic;
            Debug.Log($"{entity.name} is now {(willBeStatic ? "frozen" : "moving")}.", entity);
        }

        private void BeginDrag(VoxelEntity entity)
        {
            if (draggedBody != null || !TryGetInteractiveBody(entity, out VoxelBody body))
            {
                return;
            }

            if (IsProtectedWorld(entity))
            {
                Debug.Log("The protected world entity cannot be dragged.", entity);
                return;
            }

            draggedBody = body;
            draggedEntity = entity;
            draggedBodyWasStatic = entity.IsStatic;

            Vector3 localFaceCenter = new Vector3(
                hit.x + 0.5f + hitNormal.x * 0.5f,
                hit.y + 0.5f + hitNormal.y * 0.5f,
                hit.z + 0.5f + hitNormal.z * 0.5f);
            Vector3 faceCenterWorld = entity.transform.TransformPoint(localFaceCenter);
            Ray cameraRay = CenterCameraRay();

            dragAnchorLocal = entity.transform.InverseTransformPoint(faceCenterWorld);
            dragDistance = Vector3.Dot(faceCenterWorld - cameraRay.origin, cameraRay.direction);
            dragDistance = Mathf.Clamp(
                dragDistance,
                minimumDragDistance,
                Mathf.Max(minimumDragDistance, maximumDragDistance));

            // Static bodies do not consume force commands. Make a frozen body dynamic only
            // for the duration of the grab, then restore its prior state in EndDrag.
            if (draggedBodyWasStatic)
            {
                entity.IsStatic = false;
            }

            ApplyDragForce();
        }

        private void ApplyDragForce()
        {
            if (draggedBody == null || draggedEntity == null)
            {
                EndDrag();
                return;
            }

            Ray cameraRay = CenterCameraRay();
            Vector3 targetAnchorWorld = cameraRay.GetPoint(dragDistance);
            Vector3 currentAnchorWorld = draggedEntity.transform.TransformPoint(dragAnchorLocal);
            Vector3 anchorVelocity = GetPointVelocity(draggedBody, draggedEntity, currentAnchorWorld);
            Vector3 acceleration =
                (targetAnchorWorld - currentAnchorWorld) * dragSpring -
                anchorVelocity * dragDamping;

            if (maximumDragAcceleration > 0.0f)
            {
                acceleration = Vector3.ClampMagnitude(acceleration, maximumDragAcceleration);
            }

            draggedBody.AddForceAtPosition(
                acceleration,
                currentAnchorWorld,
                VoxelBodyForceMode.Acceleration);
        }

        private void EndDrag()
        {
            if (draggedBody != null)
            {
                if (draggedBodyWasStatic)
                {
                    StopBodyMotion(draggedBody);
                    draggedEntity.IsStatic = true;
                }
            }

            draggedBody = null;
            draggedEntity = null;
        }

        private bool TryGetInteractiveBody(VoxelEntity entity, out VoxelBody body)
        {
            if (entity != null && entity.TryGetComponent(out body) && body.enabled)
            {
                return true;
            }

            body = null;
            Debug.Log("The targeted voxel entity does not have an enabled VoxelBody.", entity);
            return false;
        }

        private bool IsProtectedWorld(VoxelEntity entity)
        {
            // Flag-based (not reference-based) so it keeps working for entities materialized by /load.
            return entity != null && entity.IsProtected;
        }

        private Ray CenterCameraRay()
        {
            return mainCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0.0f));
        }

        private static Vector3 GetPointVelocity(
            VoxelBody body,
            VoxelEntity entity,
            Vector3 pointWorld)
        {
            VoxelBodyData data = body.GetDataCopy();
            Vector3 linearVelocity = new Vector3(
                data.motionVelocity.LinearVelocity.x,
                data.motionVelocity.LinearVelocity.y,
                data.motionVelocity.LinearVelocity.z);
            Vector3 angularVelocityLocal = new Vector3(
                data.motionVelocity.AngularVelocity.x,
                data.motionVelocity.AngularVelocity.y,
                data.motionVelocity.AngularVelocity.z);
            Vector3 angularVelocityWorld = entity.transform.rotation * angularVelocityLocal;
            Vector3 centerOfMassWorld = entity.transform.TransformPoint(new Vector3(
                data.massProperties.centerOfMass.x,
                data.massProperties.centerOfMass.y,
                data.massProperties.centerOfMass.z));

            return linearVelocity + Vector3.Cross(
                angularVelocityWorld,
                pointWorld - centerOfMassWorld);
        }

        private static void StopBodyMotion(VoxelBody body)
        {
            VoxelBodyData data = body.GetDataCopy();
            Unity.Physics.MotionVelocity velocity = data.motionVelocity;
            velocity.LinearVelocity = float3.zero;
            velocity.AngularVelocity = float3.zero;
            data.motionVelocity = velocity;
            body.CopyDataFrom(data);
        }

        protected override void HandleMiddleClick()
        {
            if (DevConsole.IsOpen)
            {
                return;
            }

            Block block = hitTarget.GetBlock(hit);
            // Announce the pick; the hand inventory (if present) selects the matching palette entry,
            // which is what sets handblock. Writing handblock here is pointless — the inventory
            // re-asserts its cursor's block every frame. Unstocked blocks are ignored by design.
            BlockPicked?.Invoke(block);
            Debug.Log($"Picked block: {block.data} | meta: {hitTarget.GetMeta(hit).data}");
        }

        /// <summary>
        /// Spark tool: energize the targeted conductor by forcing it into the WireWorld "head" state,
        /// injecting a current the CA then propagates. Only blocks the CA treats as conductors are
        /// affected — a conducting subtype (conductor/motor) currently in the idle or tail group; the
        /// same low-byte classification <see cref="WireWorldJob"/> uses. Air, non-wire blocks, inert
        /// wire subtypes (rootstone/chimes), and cells already in the head state are left untouched.
        /// The write marks the brick dirty, so the spark is picked up on the next tick like any edit.
        /// </summary>
        private void SparkBlock()
        {
            ushort id = hitTarget.GetBlock(hit).data;

            if (!WireBits.IsConductingSubtype(WireBits.Subtype(id)))
            {
                return; // air, or a non-conducting subtype (inert wire / unrelated block)
            }

            bool isWire = WireBits.IsIdle(id) || WireBits.IsTail(id) || WireBits.IsHead(id);
            if (!isWire || WireBits.IsHead(id))
            {
                return; // not a wire in a sparkable state, or already a head
            }

            hitTarget.SetBlock(hit, new Block(WireBits.WithGroup(id, WireBits.HeadGroup)));
        }
    }
}
