using System;
using System.Collections.Generic;
using Dynamics;
using Titania;
using Unity.Mathematics;
using UnityEngine;
using Caelix;
using Caelix;

namespace Titania.Interaction
{
    public enum VoxelInteractionTool
    {
        BreakPlace,
        FreezeMove,
        Spark,
        EntityCopy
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

        [Header("Entity Copy Tool")]
        [Tooltip("Drops the copied entity in front of the camera. Works with any tool selected.")]
        [SerializeField] private KeyCode dropCopyKey = KeyCode.U;

        [Tooltip("Launches the copied entity away from the camera. Works with any tool selected.")]
        [SerializeField] private KeyCode shootCopyKey = KeyCode.I;

        [Tooltip("How far in front of the camera a dropped or shot copy appears.")]
        [SerializeField, Min(0.5f)] private float copySpawnDistance = 4.0f;

        [Tooltip("Launch speed given to a copy shot with the shoot key.")]
        [SerializeField, Min(0.0f)] private float copyShootSpeed = 22.0f;

        [Tooltip("Radius in voxels around the paste anchor that the paste preview draws. Larger " +
                 "copies are clipped to this and faded out at the edge so the view stays readable.")]
        [SerializeField, Min(1.0f)] private float pastePreviewRadius = 14.0f;

        private VoxelBody draggedBody;
        private VoxelEntity draggedEntity;
        private bool draggedBodyWasStatic;
        private Vector3 dragAnchorLocal;
        private float dragDistance;

        // Scripted (cutscene) control. A scripted drag holds the same spring as a player drag, but
        // reads its target point from the scene instead of from the camera ray, which is what lets
        // the camera look away — or fly off — while the grab keeps holding.
        private bool playerInputEnabled = true;
        private bool scriptedDrag;
        private Transform scriptedDragTarget;
        private Vector3 scriptedDragTargetOffset;
        private Vector3 scriptedDragFallbackTarget;

        // Cursor preview state. The shape stamp and the paste preview share one mesh renderer;
        // which of them fills it is decided per frame by the selected tool.
        private VoxelCursorPreview cursorPreview;
        private readonly List<int3> shapeCells = new();
        private readonly EntityClipboard clipboard = new();
        private List<VoxelEntity> entityCache;

        // Rotated payload offsets that survive the preview clip, cached so a large copy is swept
        // only when the copy or the face orientation changes — not on every cursor step.
        private readonly List<int3> pasteVisibleOffsets = new();
        private bool[] pasteVisibleBlocked = Array.Empty<bool>();
        private int pasteCacheVersion = -1;
        private int3x3 pasteCacheRotation;
        private bool pasteCacheValid;
        private float pasteVisibleRadius = 1.0f;

        // Upper bound on preview voxels. A copy denser than this inside the clip radius has its
        // preview pulled in to the nearest cells; the placement itself is never truncated.
        private const int MaxPastePreviewCells = 2000;

        private static readonly Color BreakColor = new(1.0f, 0.40f, 0.26f, 0.85f);
        private static readonly Color PlaceColor = new(0.40f, 0.95f, 0.62f, 0.75f);
        private static readonly Color PasteColor = new(0.48f, 0.82f, 1.0f, 0.75f);
        private static readonly Color PasteRejectedColor = new(1.0f, 0.30f, 0.28f, 0.95f);
        private static readonly Color PasteDimmedColor = new(1.0f, 0.55f, 0.45f, 0.35f);
        private static readonly Color TargetColor = new(1.0f, 1.0f, 1.0f, 0.70f);

        public VoxelInteractionTool InteractionTool => interactionTool;
        public bool IsDragging => draggedBody != null;

        /// <summary>The entity currently held by either a player drag or a scripted drag.</summary>
        public VoxelEntity DraggedEntity => draggedEntity;

        /// <summary>True while a drag is being driven by a script rather than by the mouse.</summary>
        public bool IsScriptedDragging => scriptedDrag && draggedBody != null;

        /// <summary>
        /// Whether the player may drive this tool. Turning it off is how a cutscene takes the tools
        /// away without disabling the component — a scripted drag must keep running, and the
        /// component's own OnDisable would drop it.
        /// </summary>
        public bool PlayerInputEnabled
        {
            get => playerInputEnabled;
            set
            {
                if (playerInputEnabled == value)
                {
                    return;
                }

                playerInputEnabled = value;

                if (!value && !scriptedDrag)
                {
                    EndDrag(); // a hand-held body must not stay held once control is taken away
                }
            }
        }

        /// <summary>
        /// Hides the voxel cursor preview without changing the selected tool. A cutscene turns this
        /// on so the 3D cursor does not sit in the middle of a shot; the drag spring is a separate
        /// visual and stays visible.
        /// </summary>
        public bool CursorPreviewSuppressed { get; set; }

        /// <summary>The single-slot entity copy buffer shared by the paste tool and the drop/shoot keys.</summary>
        public EntityClipboard Clipboard => clipboard;

        /// <summary>
        /// Raised when the BreakPlace pick (middle mouse) reads a voxel. Listeners (e.g. the hand
        /// inventory) decide what to do with it — the tool itself no longer owns block selection.
        /// </summary>
        public event Action<Block> BlockPicked;

        /// <summary>
        /// Raised after a player interaction so the HUD can show short, local feedback.
        /// </summary>
        public event Action<string> OperationPerformed;

        private DragSpringVisual dragSpringVisual;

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

            // The engine's single-cube marker cannot describe a shaped stamp or a pasted entity,
            // so the mesh preview below replaces it outright.
            if (pointed != null)
            {
                pointed.gameObject.SetActive(false);
                pointed = null;
            }

            CursorShape.Changed += OnCursorShapeChanged;
        }

        private void Update()
        {
            // A scripted drag survives both of these: the console stealing focus, and the cutscene
            // having taken the tools away from the player in the first place.
            bool inputBlocked = DevConsole.IsOpen || !playerInputEnabled;

            if (inputBlocked)
            {
                if (!scriptedDrag)
                {
                    EndDrag(); // don't keep dragging while the console has focus
                }
            }
            else
            {
                HandleCursorShapeInput();
                HandleCopySpawnInput();
            }

            if (draggedBody == null)
            {
                return;
            }

            if (!scriptedDrag && !Input.GetMouseButton(1))
            {
                EndDrag(true);
                return;
            }

            UpdateDragVisual();
        }

        // The drag force is a per-tick acceleration command. Sending it per render frame would
        // apply it more than once in ticks that span two frames, so it goes out on the fixed step,
        // which is the server's tick clock.
        private void FixedUpdate()
        {
            if (draggedBody != null)
            {
                ApplyDragForce();
            }
        }

        // The base class raycasts in LateUpdate; the preview must be rebuilt from that same frame's
        // hit, so it hooks in right after. The base call is explicit because this method hides it.
        public new void LateUpdate()
        {
            base.LateUpdate();
            UpdateCursorPreview();
        }

        private void OnDisable()
        {
            EndDrag();
            cursorPreview?.Hide();
        }

        private void OnDestroy()
        {
            CursorShape.Changed -= OnCursorShapeChanged;
            dragSpringVisual?.Dispose();
            cursorPreview?.Dispose();
        }

        private void OnCursorShapeChanged()
        {
            cursorPreview?.Invalidate();
            Announce(CursorShape.Describe());
        }

        /// <summary>
        /// Alt + wheel resizes the cursor, Ctrl + wheel cycles the shape. Both modifiers suppress
        /// the hand palette's own wheel handling, so one notch never does two things at once.
        /// </summary>
        private void HandleCursorShapeInput()
        {
            float scroll = Input.mouseScrollDelta.y;
            if (Mathf.Abs(scroll) < 0.01f)
            {
                return;
            }

            int steps = scroll > 0.0f ? 1 : -1;

            if (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt))
            {
                CursorShape.Resize(steps);
            }
            else if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
            {
                CursorShape.CycleKind(steps);
            }
        }

        private void HandleCopySpawnInput()
        {
            if (dropCopyKey != KeyCode.None && Input.GetKeyDown(dropCopyKey))
            {
                SpawnCopyFromCamera(0.0f);
            }

            if (shootCopyKey != KeyCode.None && Input.GetKeyDown(shootCopyKey))
            {
                SpawnCopyFromCamera(copyShootSpeed);
            }
        }

        public void SelectInteractionTool(VoxelInteractionTool tool)
        {
            if (interactionTool == tool)
            {
                return;
            }

            if (!scriptedDrag)
            {
                EndDrag();
            }

            interactionTool = tool;
        }

        protected override void HandleLeftClick()
        {
            if (!AcceptsPlayerInput)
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

            if (interactionTool == VoxelInteractionTool.EntityCopy)
            {
                Announce(clipboard.HasContent ? $"Holding {clipboard.SourceName}" : "MMB to copy");
                return;
            }

            Block removedBlock = hitTarget.GetBlock(hit);
            GenerateStamp(placing: false);

            int removed = 0;
            foreach (int3 cell in shapeCells)
            {
                if (hitTarget.GetBlock(cell).isEmpty)
                {
                    continue; // nothing there — skip so the count reports real work
                }

                hitTarget.SetBlock(cell, Block.Empty);
                removed++;
            }

            Announce(removed == 1
                ? $"Broke {FormatBlock(removedBlock.data)}"
                : $"Broke {removed} voxels");
        }

        protected override void HandleRightClick()
        {
            if (!AcceptsPlayerInput)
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

            bool detached = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);

            if (interactionTool == VoxelInteractionTool.EntityCopy)
            {
                PasteClipboard(detached);
                return;
            }

            Block block = new Block(handblock);
            GenerateStamp(placing: true);

            if (detached)
            {
                // Built from the free cells only, exactly like an attached place. A detached body
                // spawned overlapping solid voxels would be shoved out by the solver on the next tick.
                int3 anchor = hit + hitNormal;
                VoxelEntity detachedEntity = null;
                int detachedCount = 0;

                foreach (int3 cell in shapeCells)
                {
                    if (!hitTarget.GetBlock(cell).isEmpty)
                    {
                        continue;
                    }

                    detachedEntity ??= CreateAlignedDetachedEntity(anchor);
                    int3 local = DetachedEntityBlockPosition + (cell - anchor);
                    detachedEntity.SetBlock(local, block);
                    detachedEntity.SetMeta(local, NewBlockMeta());
                    detachedCount++;
                }

                Announce(detachedCount switch
                {
                    0 => "No free space",
                    1 => $"Placed {FormatBlock(block.data)} (detached)",
                    _ => $"Placed {detachedCount} voxels (detached)"
                });
                return;
            }

            int placed = 0;
            foreach (int3 cell in shapeCells)
            {
                if (!hitTarget.GetBlock(cell).isEmpty)
                {
                    continue; // never overwrite existing voxels — the preview shows the same rule
                }

                hitTarget.SetBlock(cell, block);
                hitTarget.SetMeta(cell, NewBlockMeta());
                placed++;
            }

            Announce(placed == 1
                ? $"Placed {FormatBlock(block.data)}"
                : $"Placed {placed} voxels");
        }

        /// <summary>
        /// Fills <see cref="shapeCells"/> with the voxels the stamp covers. A break stamp is
        /// anchored on the pointed voxel and runs into the surface; a place stamp is anchored on the
        /// face in front of it and runs out of it. At size 1 this is the classic single-block cursor.
        /// </summary>
        private void GenerateStamp(bool placing)
        {
            int3 origin = placing ? hit + hitNormal : hit;
            CursorShape.Generate(shapeCells, origin, hitNormal, intoSurface: !placing);
        }

        /// <summary>
        /// Fresh per-voxel metadata for the block currently in hand. Grass and PLANT (fern seed)
        /// carry per-voxel CA state; everything else is placed cleared. Both randomised seeds are
        /// drawn per voxel, so a shaped stamp of grass varies across its own footprint.
        /// </summary>
        private Meta NewBlockMeta()
        {
            if (handblock == Blocks.GRASS.id)
            {
                return RandomGrassMeta();
            }

            if (handblock == Blocks.PLANT.id)
            {
                return RandomFernSeedMeta();
            }

            return new Meta { data = 0 };
        }

        // Detached single-voxel entities put their voxel at the centre of their first sector rather
        // than at local (0,0,0). The origin is a sector corner, where the voxel touches the corner of
        // eight sectors at once; sitting in the middle keeps the whole Moore neighbourhood inside one
        // allocated sector. The entity transform is offset to compensate, so the voxel still appears
        // exactly where it was placed.
        private static readonly int3 DetachedEntityBlockPosition =
            new int3(Sector.SECTOR_SIZE_IN_BLOCKS / 2);

        private VoxelEntity CreateAlignedDetachedEntity(
            int3 targetBlockPosition,
            string name = "Detached Voxel Block",
            bool? isStatic = null)
        {
            Transform targetTransform = hitTarget.transform;
            GameObject obj = new GameObject(name);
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
            if (isStatic.HasValue)
            {
                // Awake consumes the serialized flag, so it has to be set while still inactive.
                entity.IsStatic = isStatic.Value;
            }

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
            if (!SetFrozen(entity, entity != null && !entity.IsStatic, out string message))
            {
                Debug.Log(message, entity);
            }

            Announce(message);
        }

        /// <summary>
        /// Freezes or unfreezes an entity, exactly as the FreezeMove tool's left click does.
        /// Public so scripted playback (Timeline, console) can open a shot by releasing a body.
        /// </summary>
        /// <param name="frozen">True to make the entity static, false to let it move.</param>
        /// <param name="message">Short human-readable result, suitable for the HUD.</param>
        /// <returns>False when the entity has no usable body, or is the protected world.</returns>
        public bool SetFrozen(VoxelEntity entity, bool frozen, out string message)
        {
            if (!TryGetInteractiveBody(entity, out VoxelBody body))
            {
                message = "No movable body";
                return false;
            }

            if (!frozen && IsProtectedWorld(entity))
            {
                message = "Protected";
                return false;
            }

            if (body == draggedBody)
            {
                EndDrag();
            }

            if (frozen)
            {
                StopBodyMotion(body);
            }

            entity.IsStatic = frozen;
            Debug.Log($"{entity.name} is now {(frozen ? "frozen" : "moving")}.", entity);
            message = frozen ? "Frozen" : "Unfrozen";
            return true;
        }

        /// <summary>
        /// Starts a drag that a script steers, not the mouse.
        ///
        /// The spring, the anchor and the force are the player's; only the target point differs. A
        /// player drag holds the body at a fixed distance along the camera's centre ray, so the held
        /// part is pinned to the middle of the screen. Here the target is a scene Transform (or a
        /// fixed world point), so the camera is free to look elsewhere, cut away, or fly out of the
        /// room while the grab keeps holding - which is what keeps a held-open door open.
        /// </summary>
        /// <param name="entity">The entity to grab.</param>
        /// <param name="anchorWorld">
        /// The world point on the body to hold by. Pass null to hold it by its centre of mass, which
        /// is the stable choice for a scripted shot: it neither spins the body nor depends on which
        /// face a camera happens to see.
        /// </param>
        /// <param name="target">The Transform to pull the anchor toward. Null holds it in place.</param>
        /// <param name="targetOffset">
        /// Offset from <paramref name="target"/>, in that Transform's local space. With a null
        /// target it is a world offset from the anchor's start point, which is how you script a
        /// straight pull without animating anything.
        /// </param>
        public bool BeginScriptedDrag(
            VoxelEntity entity,
            Vector3? anchorWorld,
            Transform target,
            Vector3 targetOffset,
            out string message)
        {
            EndDrag(); // a scripted grab always wins over whatever was held

            if (!TryGetInteractiveBody(entity, out VoxelBody body))
            {
                message = "No movable body";
                return false;
            }

            if (IsProtectedWorld(entity))
            {
                message = "Protected";
                return false;
            }

            Vector3 anchor = anchorWorld ?? CenterOfMassWorld(body, entity);

            draggedBody = body;
            draggedEntity = entity;
            draggedBodyWasStatic = entity.IsStatic;
            dragAnchorLocal = entity.transform.InverseTransformPoint(anchor);

            // Kept current even though a scripted drag does not read it, so that handing the grab
            // back to the player mid-shot does not snap the body toward the camera.
            dragDistance = Mathf.Clamp(
                Vector3.Dot(anchor - transform.position, transform.forward),
                minimumDragDistance,
                Mathf.Max(minimumDragDistance, maximumDragDistance));

            scriptedDrag = true;
            scriptedDragTarget = target;
            scriptedDragTargetOffset = targetOffset;
            scriptedDragFallbackTarget = anchor + targetOffset;

            // Static bodies do not consume force commands. Same deal as the player drag: go dynamic
            // for the length of the grab, and restore the prior state in EndDrag.
            if (draggedBodyWasStatic)
            {
                entity.IsStatic = false;
            }

            dragSpringVisual ??= new DragSpringVisual(transform);
            dragSpringVisual.Show();
            ApplyDragForce();

            message = $"Dragging {entity.name}";
            return true;
        }

        /// <summary>Ends a scripted drag. Leaves a drag the player is holding alone.</summary>
        public void EndScriptedDrag()
        {
            if (scriptedDrag)
            {
                EndDrag();
            }
        }

        private void BeginDrag(VoxelEntity entity)
        {
            if (draggedBody != null || !TryGetInteractiveBody(entity, out VoxelBody body))
            {
                if (draggedBody == null)
                {
                    Announce("No movable body");
                }

                return;
            }

            if (IsProtectedWorld(entity))
            {
                Debug.Log("The protected world entity cannot be dragged.", entity);
                Announce("Protected");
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

            dragSpringVisual ??= new DragSpringVisual(transform);
            dragSpringVisual.Show();
            ApplyDragForce();
            Announce("Moving");
        }

        private void ApplyDragForce()
        {
            if (draggedBody == null || draggedEntity == null)
            {
                EndDrag();
                return;
            }

            Vector3 targetAnchorWorld = CurrentDragTargetWorld();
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

        private void UpdateDragVisual()
        {
            if (draggedBody == null || draggedEntity == null)
            {
                return;
            }

            dragSpringVisual?.Update(
                draggedEntity.transform.TransformPoint(dragAnchorLocal),
                CurrentDragTargetWorld(),
                mainCamera);
        }

        private void EndDrag(bool announce = false)
        {
            bool wasDragging = draggedBody != null;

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
            scriptedDrag = false;
            scriptedDragTarget = null;
            dragSpringVisual?.Hide();

            if (announce && wasDragging)
            {
                Announce("Released");
            }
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

        /// <summary>Player input is live only when nothing else has taken the controls.</summary>
        private bool AcceptsPlayerInput => playerInputEnabled && !DevConsole.IsOpen;

        /// <summary>
        /// Where the drag spring is pulling. The camera ray for a player drag; a scene point for a
        /// scripted one. A scripted target destroyed mid-shot falls back to the point captured at
        /// the start, so the grab holds instead of snapping to the world origin.
        /// </summary>
        private Vector3 CurrentDragTargetWorld()
        {
            if (!scriptedDrag)
            {
                return CenterCameraRay().GetPoint(dragDistance);
            }

            return scriptedDragTarget != null
                ? scriptedDragTarget.TransformPoint(scriptedDragTargetOffset)
                : scriptedDragFallbackTarget;
        }

        private static Vector3 CenterOfMassWorld(VoxelBody body, VoxelEntity entity)
        {
            VoxelBodyData data = body.GetDataCopy();
            return entity.transform.TransformPoint(new Vector3(
                data.massProperties.centerOfMass.x,
                data.massProperties.centerOfMass.y,
                data.massProperties.centerOfMass.z));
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
            if (!AcceptsPlayerInput)
            {
                return;
            }

            if (interactionTool == VoxelInteractionTool.EntityCopy)
            {
                if (clipboard.TryCapture(hitTarget, hit, hitNormal, CurrentViewAxis(), out string result))
                {
                    cursorPreview?.Invalidate();
                }

                Announce(result);
                return;
            }

            Block block = hitTarget.GetBlock(hit);
            // Announce the pick; the hand inventory (if present) selects the matching palette entry,
            // which is what sets handblock. Writing handblock here is pointless — the inventory
            // re-asserts its cursor's block every frame. Unstocked blocks are ignored by design.
            BlockPicked?.Invoke(block);
            Announce($"Pick {FormatBlock(block.data)}");
            // The local coordinate is logged because it is the one number a scripted drag needs and
            // cannot get any other way: it names a voxel in the body's own frame, which stays true
            // however the body later moves.
            PhysicsInfo physicsInfo = hitTarget.GetSlot<PhysicsInfo>(SectorSlotId.PhysicsInfo, hit);
            string physicsKeyMark = IsPhysicsKey(hitTarget, hit) ? " (K)" : string.Empty;
            Debug.Log(
                $"Picked block: {block.data} | meta: {hitTarget.GetMeta(hit).data} | " +
                $"physics: 0x{physicsInfo.data:X2}{physicsKeyMark} | " +
                $"voxel {hit.x},{hit.y},{hit.z} of {hitTarget.name}");
        }

        private static bool IsPhysicsKey(VoxelEntity entity, int3 position)
        {
            VoxelEntityData data = entity.GetDataCopy();
            int sectorShift = Sector.SHIFT_IN_BLOCKS + Sector.SHIFT_IN_BRICKS;
            int3 sectorPosition = new(
                position.x >> sectorShift,
                position.y >> sectorShift,
                position.z >> sectorShift);

            if (!data.sectors.TryGetValue(sectorPosition, out SectorHandle sector))
            {
                return false;
            }

            int sectorMask = Sector.BRICK_MASK | (Sector.SECTOR_MASK << Sector.SHIFT_IN_BLOCKS);
            int x = position.x & sectorMask;
            int y = position.y & sectorMask;
            int z = position.z & sectorMask;
            int voxelIndex = Sector.ToBlockIdx(
                x & Sector.BRICK_MASK,
                y & Sector.BRICK_MASK,
                z & Sector.BRICK_MASK);
            int maskOffset = (voxelIndex >> 6) * sizeof(ulong);
            ulong mask = sector.Get().GetBrickAux<ulong>(
                SectorSlotId.PhysicsInfo,
                x >> Sector.SHIFT_IN_BLOCKS,
                y >> Sector.SHIFT_IN_BLOCKS,
                z >> Sector.SHIFT_IN_BLOCKS,
                maskOffset);

            return (mask & (1UL << (voxelIndex & 63))) != 0;
        }

        /// <summary>
        /// Spark tool: energize the targeted wire by forcing it into the WireWorld "head" state.
        /// A freshly sparked idle chime starts from the zero ratio and applies its own operation.
        /// The write marks the brick dirty, so the spark is picked up on the next tick like any edit.
        /// </summary>
        private void SparkBlock()
        {
            ushort id = hitTarget.GetBlock(hit).data;

            if (!WireBits.IsConductingSubtype(WireBits.Subtype(id)))
            {
                Announce("Not conductive");
                return; // air, or a non-conducting subtype (inert wire / unrelated block)
            }

            bool isWire = WireBits.IsIdle(id) || WireBits.IsTail(id) || WireBits.IsHead(id);
            if (!isWire || WireBits.IsHead(id))
            {
                Announce(WireBits.IsHead(id) ? "Already sparked" : "Not conductive");
                return; // not a wire in a sparkable state, or already a head
            }

            int subtype = WireBits.Subtype(id);
            if (WireBits.IsIdle(id) && WireBits.IsChimeSubtype(subtype))
            {
                short meta = subtype == WireBits.CoreSubtype
                    ? ChimeMeta.Zero(add: false)
                    : ChimeMeta.ApplyPrime(ChimeMeta.Zero(add: true),
                        subtype - WireBits.FirstPrimeChimeSubtype);
                hitTarget.SetMeta(hit, new Meta { data = meta });
            }

            ushort sparkedId = WireBits.WithState(id, WireBits.HeadGroup);
            hitTarget.SetBlock(hit, new Block(sparkedId));
            Announce($"Sparked {FormatBlock(sparkedId)}");
        }

        #region Entity copy / paste

        /// <summary>
        /// Writes the copy buffer into the world at the cursor.
        ///
        /// The picked voxel lands in front of the face being pointed at, and the payload is turned so
        /// the picked face ends up pressed against that surface — its normal maps onto the *opposite*
        /// of the target normal, because the face you picked by is the face the copy stands on. Pick
        /// the bottom of a pole lying on the ground, point at the ground, and the pole stands upright.
        /// Placement is refused outright if any payload voxel would land in occupied space.
        /// </summary>
        private void PasteClipboard(bool detached)
        {
            if (!clipboard.HasContent)
            {
                Announce("Nothing copied");
                return;
            }

            int3 basePosition = hit + hitNormal;
            int3x3 rotation = CurrentPasteRotation();
            EntityClipboard.Voxel[] voxels = clipboard.Voxels;
            RefreshEntityCache();

            for (int i = 0; i < voxels.Length; i++)
            {
                int3 position = basePosition + VoxelPlacement.Rotate(rotation, voxels[i].Offset);
                if (VoxelPlacement.IsOccupied(entityCache, hitTarget, position))
                {
                    Announce("Blocked");
                    return;
                }
            }

            if (detached)
            {
                // Frozen on arrival, as a free-floating copy that immediately falls apart against
                // whatever it was aligned to is almost never what the placement was aiming for.
                VoxelEntity pasted = CreateAlignedDetachedEntity(
                    basePosition,
                    $"{clipboard.SourceName} (Copy)",
                    true);

                WriteClipboardInto(pasted, DetachedEntityBlockPosition, rotation);
                Announce($"Pasted {clipboard.SourceName} (detached)");
                return;
            }

            WriteClipboardInto(hitTarget, basePosition, rotation);
            Announce($"Pasted {clipboard.SourceName}");
        }

        /// <summary>
        /// Spawns the copy buffer as a free dynamic entity in front of the camera, world-axis
        /// aligned, with the picked voxel sitting on the camera ray. A non-zero
        /// <paramref name="launchSpeed"/> throws it along that ray instead of dropping it.
        /// </summary>
        private void SpawnCopyFromCamera(float launchSpeed)
        {
            if (!clipboard.HasContent)
            {
                Announce("Nothing copied");
                return;
            }

            Ray cameraRay = CenterCameraRay();
            Vector3 spawnPoint = cameraRay.origin + cameraRay.direction * copySpawnDistance;

            GameObject obj = new GameObject($"{clipboard.SourceName} (Copy)");
            obj.SetActive(false);
            Transform objTransform = obj.transform;
            objTransform.SetPositionAndRotation(
                spawnPoint - new Vector3(
                    DetachedEntityBlockPosition.x + 0.5f,
                    DetachedEntityBlockPosition.y + 0.5f,
                    DetachedEntityBlockPosition.z + 0.5f),
                Quaternion.identity);

            var entity = obj.AddComponent<VoxelEntity>();
            entity.IsStatic = false; // Awake consumes this, so it must be set while inactive
            var body = obj.AddComponent<VoxelBody>();
            obj.SetActive(true);

            WriteClipboardInto(entity, DetachedEntityBlockPosition, VoxelPlacement.Identity);

            if (launchSpeed > 0.0f)
            {
                body.AddForce(cameraRay.direction * launchSpeed, VoxelBodyForceMode.VelocityChange);
                Announce($"Shot {clipboard.SourceName}");
                return;
            }

            Announce($"Dropped {clipboard.SourceName}");
        }

        private void WriteClipboardInto(VoxelEntity entity, int3 origin, int3x3 rotation)
        {
            EntityClipboard.Voxel[] voxels = clipboard.Voxels;
            for (int i = 0; i < voxels.Length; i++)
            {
                int3 position = origin + VoxelPlacement.Rotate(rotation, voxels[i].Offset);
                entity.SetBlock(position, new Block(voxels[i].BlockId));
                entity.SetMeta(position, new Meta { data = voxels[i].MetaData });
            }
        }

        /// <summary>
        /// The grid axis of the pointed face that currently reads as up on screen. Both the copy and
        /// the paste read it, so a copy can be re-aimed at the camera the way it looked when taken.
        /// </summary>
        private int3 CurrentViewAxis()
        {
            Transform cameraTransform = mainCamera.transform;
            return VoxelPlacement.ViewAxisInLocalSpace(
                hitTarget.transform,
                cameraTransform.up,
                cameraTransform.forward,
                hitNormal);
        }

        /// <summary>
        /// The turn a paste would use right now: the picked face is seated against the pointed
        /// surface, and of the four turns left about that surface the one that keeps the copy facing
        /// the camera the way it did when it was picked.
        /// </summary>
        private int3x3 CurrentPasteRotation()
        {
            return VoxelPlacement.AlignedRotation(
                clipboard.PickNormal,
                clipboard.PickViewAxis,
                -hitNormal,
                CurrentViewAxis());
        }

        // AllEntities builds a fresh list on every read, so it is pulled once per preview rebuild
        // or per placement rather than per voxel.
        private void RefreshEntityCache()
        {
            entityCache = targetWorld != null ? targetWorld.AllEntities : null;
        }

        #endregion

        #region Cursor preview

        /// <summary>
        /// Rebuilds the voxel cursor for the current tool. All three previews share one mesh; the
        /// preview itself skips the rebuild when nothing that shapes it has changed.
        /// </summary>
        private void UpdateCursorPreview()
        {
            cursorPreview ??= new VoxelCursorPreview(transform);

            if (!AcceptsPlayerInput || CursorPreviewSuppressed || !hitted || hitTarget == null)
            {
                cursorPreview.Hide();
                return;
            }

            bool visible = interactionTool switch
            {
                VoxelInteractionTool.BreakPlace => BuildStampPreview(),
                VoxelInteractionTool.EntityCopy => BuildPastePreview(),
                _ => BuildTargetPreview()
            };

            if (visible)
            {
                cursorPreview.Show(hitTarget.transform);
            }
            else
            {
                cursorPreview.Hide();
            }
        }

        /// <summary>
        /// Break cells (warm) and place cells (green) at once. They can never overlap: a break cell
        /// must hold a block and a place cell must be empty, so the two sets are disjoint and the
        /// shapes stay readable — a Line drills one way and builds the other.
        ///
        /// At size 1 the two would be a red cube stuck to a green cube on every surface, which is
        /// noise rather than information. That case collapses to one neutral marker on the pointed
        /// voxel; left breaks it, right places on the face you can already see.
        /// </summary>
        private bool BuildStampPreview()
        {
            var key = new CursorPreviewKey(
                hitTarget.GetEntityId(), hit, hitNormal, 0, CursorShape.Kind, CursorShape.Size, 0);

            if (!cursorPreview.BeginIfChanged(key))
            {
                return true;
            }

            if (CursorShape.IsSingleVoxel)
            {
                cursorPreview.Add(hit, TargetColor);
                cursorPreview.Build();
                return true;
            }

            GenerateStamp(placing: false);
            foreach (int3 cell in shapeCells)
            {
                if (!hitTarget.GetBlock(cell).isEmpty)
                {
                    cursorPreview.Add(cell, BreakColor);
                }
            }

            GenerateStamp(placing: true);
            foreach (int3 cell in shapeCells)
            {
                if (hitTarget.GetBlock(cell).isEmpty)
                {
                    cursorPreview.Add(cell, PlaceColor);
                }
            }

            cursorPreview.Build();
            return true;
        }

        // Plain single-voxel highlight for the tools that act on one voxel or on a whole body.
        private bool BuildTargetPreview()
        {
            var key = new CursorPreviewKey(
                hitTarget.GetEntityId(), hit, hitNormal, 2, CursorShape.Kind, 1, 0);

            if (!cursorPreview.BeginIfChanged(key))
            {
                return true;
            }

            cursorPreview.Add(hit, TargetColor);
            cursorPreview.Build();
            return true;
        }

        /// <summary>
        /// Draws where the copy buffer would land.
        ///
        /// Only voxels near the anchor are drawn and collision-tested, fading out at the clip edge.
        /// A big copy would otherwise cost a full-payload sweep on every cursor step, which is the
        /// one thing here that scales with entity size. Blocking voxels inside the clip turn bright
        /// red and dim the rest; a collision beyond the clip is caught by the click itself, which
        /// always tests the whole payload before writing anything.
        /// </summary>
        private bool BuildPastePreview()
        {
            if (!clipboard.HasContent)
            {
                return false;
            }

            // The turn follows the camera, so it belongs in the key: without it the preview would
            // keep a stale mesh when you walk round the target and the copy re-aims.
            int3 viewAxis = CurrentViewAxis();
            var key = new CursorPreviewKey(
                hitTarget.GetEntityId(), hit, hitNormal, 1, CursorShape.Kind, 1, clipboard.Version, viewAxis);

            if (!cursorPreview.BeginIfChanged(key))
            {
                return true;
            }

            int3 basePosition = hit + hitNormal;
            int3x3 rotation = VoxelPlacement.AlignedRotation(
                clipboard.PickNormal, clipboard.PickViewAxis, -hitNormal, viewAxis);
            RefreshEntityCache();
            EnsurePasteVisibleOffsets(rotation);

            float fadeStart = pasteVisibleRadius * 0.65f;
            float fadeSpan = Mathf.Max(0.001f, pasteVisibleRadius - fadeStart);

            // One occupancy pass, kept in a reusable buffer: the draw below needs both the per-cell
            // verdict and whether anything at all collided.
            if (pasteVisibleBlocked.Length < pasteVisibleOffsets.Count)
            {
                pasteVisibleBlocked = new bool[pasteVisibleOffsets.Count];
            }

            bool anyBlocked = false;
            for (int i = 0; i < pasteVisibleOffsets.Count; i++)
            {
                bool cellBlocked = VoxelPlacement.IsOccupied(
                    entityCache, hitTarget, basePosition + pasteVisibleOffsets[i]);
                pasteVisibleBlocked[i] = cellBlocked;
                anyBlocked |= cellBlocked;
            }

            for (int i = 0; i < pasteVisibleOffsets.Count; i++)
            {
                int3 offset = pasteVisibleOffsets[i];
                int3 position = basePosition + offset;
                bool blocked = pasteVisibleBlocked[i];

                float distance = math.length((float3)offset);
                float fade = distance <= fadeStart
                    ? 1.0f
                    : 1.0f - math.saturate((distance - fadeStart) / fadeSpan);

                Color color = blocked
                    ? PasteRejectedColor
                    : anyBlocked ? PasteDimmedColor : PasteColor;

                color.a *= fade;
                cursorPreview.Add(position, color);
            }

            cursorPreview.Build();
            return true;
        }

        /// <summary>
        /// Rebuilds the clipped set of rotated payload offsets, but only when the copy or the face
        /// orientation actually changed. Moving the cursor across a flat wall keeps the same
        /// rotation, so the expensive sweep of a large payload happens once, not once per voxel.
        /// </summary>
        private void EnsurePasteVisibleOffsets(int3x3 rotation)
        {
            if (pasteCacheValid &&
                pasteCacheVersion == clipboard.Version &&
                math.all(pasteCacheRotation.c0 == rotation.c0) &&
                math.all(pasteCacheRotation.c1 == rotation.c1) &&
                math.all(pasteCacheRotation.c2 == rotation.c2))
            {
                return;
            }

            pasteCacheValid = true;
            pasteCacheVersion = clipboard.Version;
            pasteCacheRotation = rotation;
            pasteVisibleOffsets.Clear();

            float radius = Mathf.Max(1.0f, pastePreviewRadius);
            int radiusSquared = Mathf.CeilToInt(radius * radius);
            EntityClipboard.Voxel[] voxels = clipboard.Voxels;

            for (int i = 0; i < voxels.Length; i++)
            {
                int3 offset = VoxelPlacement.Rotate(rotation, voxels[i].Offset);
                if (LengthSquared(offset) <= radiusSquared)
                {
                    pasteVisibleOffsets.Add(offset);
                }
            }

            pasteVisibleRadius = radius;

            if (pasteVisibleOffsets.Count <= MaxPastePreviewCells)
            {
                return;
            }

            // Denser than the budget allows: keep the cells nearest the anchor and pull the fade in
            // to where they stop, so the preview still ends in a fade instead of a hard cut.
            pasteVisibleOffsets.Sort(static (a, b) => LengthSquared(a).CompareTo(LengthSquared(b)));
            pasteVisibleOffsets.RemoveRange(
                MaxPastePreviewCells,
                pasteVisibleOffsets.Count - MaxPastePreviewCells);
            pasteVisibleRadius = Mathf.Max(1.0f, Mathf.Sqrt(LengthSquared(pasteVisibleOffsets[^1])));
        }

        private static int LengthSquared(int3 v)
        {
            return v.x * v.x + v.y * v.y + v.z * v.z;
        }

        #endregion

        private void Announce(string message)
        {
            OperationPerformed?.Invoke(message);
        }

        private static string FormatBlock(ushort id)
        {
            return $"0x{id:x4}";
        }

        /// <summary>
        /// A quiet programmer-art spring between the grabbed face and the camera-ray target.
        /// Endpoint rings make both attachment points clear without adding solid geometry.
        /// </summary>
        private sealed class DragSpringVisual : IDisposable
        {
            private const int SpringSegments = 64;
            private const int RingSegments = 40;
            private const float SpringTurns = 8.0f;

            private readonly GameObject root;
            private readonly Material material;
            private readonly LineRenderer spring;
            private readonly LineRenderer bodyAnchor;
            private readonly LineRenderer targetAnchor;

            public DragSpringVisual(Transform parent)
            {
                root = new GameObject("Drag Spring Visual");
                root.hideFlags = HideFlags.DontSave;
                root.transform.SetParent(parent, false);

                Shader shader = Shader.Find("Sprites/Default");
                material = new Material(shader)
                {
                    name = "Drag Spring Visual (Runtime)",
                    hideFlags = HideFlags.DontSave
                };

                spring = CreateLine("Spring", new Color(0.52f, 0.82f, 0.86f, 0.62f), 0.025f);
                bodyAnchor = CreateLine("Body Anchor", new Color(0.72f, 0.82f, 0.84f, 0.58f), 0.018f);
                targetAnchor = CreateLine("Target Point", new Color(0.65f, 0.95f, 1.0f, 0.78f), 0.022f);

                bodyAnchor.loop = true;
                targetAnchor.loop = true;
                Hide();
            }

            public void Show()
            {
                if (root != null)
                {
                    root.SetActive(true);
                }
            }

            public void Hide()
            {
                if (root != null)
                {
                    root.SetActive(false);
                }
            }

            public void Update(Vector3 bodyPoint, Vector3 targetPoint, Camera camera)
            {
                if (root == null || camera == null)
                {
                    return;
                }

                Vector3 delta = targetPoint - bodyPoint;
                float length = delta.magnitude;
                Vector3 axis = length > 0.0001f ? delta / length : camera.transform.forward;
                Vector3 side = Vector3.Cross(axis, camera.transform.up);
                if (side.sqrMagnitude < 0.0001f)
                {
                    side = Vector3.Cross(axis, camera.transform.right);
                }

                side.Normalize();
                Vector3 coilUp = Vector3.Cross(axis, side).normalized;
                float coilRadius = Mathf.Clamp(length * 0.025f, 0.035f, 0.12f);

                spring.positionCount = SpringSegments + 1;
                for (int i = 0; i <= SpringSegments; i++)
                {
                    float t = i / (float)SpringSegments;
                    float phase = t * SpringTurns * Mathf.PI * 2.0f;
                    float endTaper = Mathf.Sin(t * Mathf.PI);
                    Vector3 coilOffset =
                        (side * Mathf.Cos(phase) + coilUp * Mathf.Sin(phase)) *
                        (coilRadius * endTaper);
                    spring.SetPosition(i, Vector3.Lerp(bodyPoint, targetPoint, t) + coilOffset);
                }

                float targetDepth = Mathf.Max(0.01f, camera.WorldToScreenPoint(targetPoint).z);
                float targetRadius = Mathf.Clamp(targetDepth * 0.0065f, 0.04f, 0.12f);
                SetRing(targetAnchor, targetPoint, targetRadius, camera.transform.right, camera.transform.up);
                SetRing(bodyAnchor, bodyPoint, targetRadius * 0.62f, camera.transform.right, camera.transform.up);
            }

            public void Dispose()
            {
                if (root != null)
                {
                    UnityEngine.Object.Destroy(root);
                }

                if (material != null)
                {
                    UnityEngine.Object.Destroy(material);
                }
            }

            private LineRenderer CreateLine(string name, Color color, float width)
            {
                var lineObject = new GameObject(name);
                lineObject.hideFlags = HideFlags.DontSave;
                lineObject.transform.SetParent(root.transform, false);

                var line = lineObject.AddComponent<LineRenderer>();
                line.sharedMaterial = material;
                line.useWorldSpace = true;
                line.startColor = color;
                line.endColor = color;
                line.startWidth = width;
                line.endWidth = width;
                line.numCapVertices = 2;
                line.numCornerVertices = 2;
                line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                line.receiveShadows = false;
                line.textureMode = LineTextureMode.Stretch;
                return line;
            }

            private static void SetRing(
                LineRenderer line,
                Vector3 center,
                float radius,
                Vector3 right,
                Vector3 up)
            {
                line.positionCount = RingSegments;
                for (int i = 0; i < RingSegments; i++)
                {
                    float angle = i / (float)RingSegments * Mathf.PI * 2.0f;
                    line.SetPosition(
                        i,
                        center + right * (Mathf.Cos(angle) * radius) + up * (Mathf.Sin(angle) * radius));
                }
            }
        }
    }
}
