using Unity.Mathematics;
using UnityEngine;
using Caelix;
using Caelix.Client;

namespace Titania.Interaction
{
    /// <summary>
    /// The physics wand: the left button freezes and unfreezes a body, the right button holds it on
    /// a spring while it is down. The protected world entity is immune to both.
    ///
    /// Scripted playback (Timeline, console) drives the same spring through
    /// <see cref="BeginScriptedDrag"/>, which is why the drag outlives the loss of player input.
    /// </summary>
    [CreateAssetMenu(menuName = "Titania/Interaction Tools/Freeze Move", fileName = "FreezeMove")]
    public sealed class FreezeMoveTool : InteractionTool
    {
        [Header("Drag")]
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

        private EntityDrag drag;

        /// <summary>True while a body is held, by the player or by a script.</summary>
        public bool IsDragging => drag.IsDragging;

        /// <summary>True while a drag is being driven by a script rather than by the mouse.</summary>
        public bool IsScriptedDragging => drag.IsScripted && drag.IsDragging;

        /// <summary>The entity currently held by either a player drag or a scripted drag.</summary>
        public VoxelEntity DraggedEntity => drag.DraggedEntity;

        protected override void OnBound()
        {
            drag = new EntityDrag(Context);
            PushTuning(); // a scripted drag may start before the first tick
        }

        protected override void OnUnbound()
        {
            drag?.Dispose();
            drag = null;
        }

        public override void OnTick(bool selected, bool inputLive)
        {
            PushTuning(); // every frame, so Inspector edits on the runtime copy apply live

            // A scripted drag survives both of these: the console stealing focus, and the cutscene
            // having taken the tools away from the player in the first place.
            if (!inputLive)
            {
                drag.EndPlayerDrag();
            }
            else if (drag.IsPlayerDrag && !Input.GetMouseButton(1))
            {
                drag.End(announce: true);
            }

            drag.Tick();
        }

        public override void OnDeselected()
        {
            drag.EndPlayerDrag();
        }

        public override void OnPlayerInputLost()
        {
            drag.EndPlayerDrag(); // a hand-held body must not stay held once control is taken away
        }

        public override void OnHostDisabled()
        {
            drag.End();
        }

        public override void OnLeftClick()
        {
            ToggleFreeze(Context.HitTarget);
        }

        public override void OnRightClick()
        {
            if (drag.IsDragging)
            {
                return;
            }

            int3 hit = Context.Hit;
            int3 hitNormal = Context.HitNormal;

            // The grabbed point is the centre of the face that was clicked, in the body's own frame.
            var anchorLocal = new Vector3(
                hit.x + 0.5f + hitNormal.x * 0.5f,
                hit.y + 0.5f + hitNormal.y * 0.5f,
                hit.z + 0.5f + hitNormal.z * 0.5f);

            drag.TryBeginPlayerDrag(Context.HitTarget, anchorLocal, out string message);

            if (message != null)
            {
                Context.Announce(message);
            }
        }

        /// <summary>
        /// Freezes or unfreezes an entity, exactly as this tool's left click does.
        /// Public so scripted playback (Timeline, console) can open a shot by releasing a body.
        /// </summary>
        /// <param name="frozen">True to make the entity static, false to let it move.</param>
        /// <param name="message">Short human-readable result, suitable for the HUD.</param>
        /// <returns>False when the entity has no usable body, or is the protected world.</returns>
        public bool SetFrozen(VoxelEntity entity, bool frozen, out string message)
        {
            if (!EntityViewHelpers.TryGetInteractiveView(entity, out _))
            {
                message = "No movable body";
                return false;
            }

            if (!frozen && EntityViewHelpers.IsProtected(entity))
            {
                message = "Protected";
                return false;
            }

            if (entity == drag.DraggedEntity)
            {
                drag.End();
            }

            // The server zeroes the body's velocity when it freezes it, so there is nothing to stop
            // from here.
            Context.Client?.SetEntityStatic(entity.PersistentGuid, frozen, Context.WorldId);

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
        /// face a camera happens to see. The server owns the exact centre of mass; the client only
        /// estimates one for the spring visual.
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
            return drag.TryBeginScriptedDrag(entity, anchorWorld, target, targetOffset, out message);
        }

        /// <summary>Ends a scripted drag. Leaves a drag the player is holding alone.</summary>
        public void EndScriptedDrag()
        {
            drag.EndScriptedDrag();
        }

        private void PushTuning()
        {
            drag.Tuning = new EntityDragTuning
            {
                MinimumDistance = minimumDragDistance,
                MaximumDistance = maximumDragDistance,
                Spring = dragSpring,
                Damping = dragDamping,
                MaximumAcceleration = maximumDragAcceleration,
            };
        }

        private void ToggleFreeze(VoxelEntity entity)
        {
            EntityView view = EntityViewHelpers.ViewOf(entity);
            if (!SetFrozen(entity, view != null && !view.IsStatic, out string message))
            {
                Debug.Log(message, entity);
            }

            Context.Announce(message);
        }

        private void Reset()
        {
            SetPresentationDefaults(
                "Freeze / Move",
                "Freeze-Move",
                "TAB\nLMB\nRMB (HOLD)\nMMB",
                "NEXT TOOL\nFREEZE / UNFREEZE\nMOVE\nPICK");
        }
    }
}
