using System;
using Unity.Mathematics;
using UnityEngine;
using Caelix;
using Caelix.Client;
using Caelix.Simulation;
using Caelix.Utils;

namespace Titania.Interaction
{
    /// <summary>
    /// The spring the server is asked to run. Owned by the tool, so the numbers stay authorable on
    /// the tool asset while the state machine below stays free of serialized fields.
    /// </summary>
    public struct EntityDragTuning
    {
        public float MinimumDistance;
        public float MaximumDistance;
        public float Spring;
        public float Damping;
        public float MaximumAcceleration;
    }

    /// <summary>
    /// One held grab: the body, the anchor on it, and where the anchor is being pulled. The server
    /// owns the spring itself; this only decides the target point and refreshes it every frame.
    ///
    /// A drag is either the player's (target follows the camera ray) or a script's (target is a
    /// scene Transform). Both use the same anchor, the same spring, and the same force.
    /// </summary>
    public sealed class EntityDrag : IDisposable
    {
        private readonly IInteractionContext context;

        private VoxelEntity draggedEntity;
        private bool draggedBodyWasStatic;
        private bool dragAnchorAtCenterOfMass;
        private Vector3 dragAnchorLocal;
        private float dragDistance;

        // Scripted (cutscene) control. A scripted drag holds the same spring as a player drag, but
        // reads its target point from the scene instead of from the camera ray, which is what lets
        // the camera look away — or fly off — while the grab keeps holding.
        private bool scriptedDrag;
        private Transform scriptedDragTarget;
        private Vector3 scriptedDragTargetOffset;
        private Vector3 scriptedDragFallbackTarget;

        private DragSpringVisual dragSpringVisual;

        public EntityDrag(IInteractionContext context)
        {
            this.context = context;
        }

        /// <summary>Spring numbers sent with every refresh. Set from the owning tool each frame.</summary>
        public EntityDragTuning Tuning { get; set; }

        /// <summary>The entity currently held by either a player drag or a scripted drag.</summary>
        public VoxelEntity DraggedEntity => draggedEntity;

        public bool IsDragging => draggedEntity != null;

        /// <summary>True while a drag is being driven by a script rather than by the mouse.</summary>
        public bool IsScripted => scriptedDrag;

        /// <summary>True while the player is holding a body by hand.</summary>
        public bool IsPlayerDrag => IsDragging && !IsScripted;

        /// <summary>
        /// Grabs a body by a point in its own frame, on behalf of the player. Refuses silently when
        /// something is already held; otherwise <paramref name="message"/> carries the HUD result.
        /// </summary>
        public bool TryBeginPlayerDrag(VoxelEntity entity, Vector3 anchorLocal, out string message)
        {
            message = null;

            if (draggedEntity != null)
            {
                return false;
            }

            if (!EntityViewHelpers.TryGetInteractiveView(entity, out EntityView view))
            {
                message = "No movable body";
                return false;
            }

            if (EntityViewHelpers.IsProtected(entity))
            {
                Debug.Log("The protected world entity cannot be dragged.", entity);
                message = "Protected";
                return false;
            }

            draggedEntity = entity;
            draggedBodyWasStatic = view.IsStatic;
            dragAnchorAtCenterOfMass = false;
            dragAnchorLocal = anchorLocal;

            Vector3 faceCenterWorld = EntityViewHelpers.ToWorld(view, dragAnchorLocal);
            Ray cameraRay = context.CenterCameraRay();

            dragDistance = Vector3.Dot(faceCenterWorld - cameraRay.origin, cameraRay.direction);
            dragDistance = Mathf.Clamp(
                dragDistance,
                Tuning.MinimumDistance,
                Mathf.Max(Tuning.MinimumDistance, Tuning.MaximumDistance));

            // Static bodies do not consume force commands. Make a frozen body dynamic only
            // for the duration of the grab, then restore its prior state in End.
            if (draggedBodyWasStatic)
            {
                context.Client?.SetEntityStatic(entity.PersistentGuid, false, context.WorldId);
            }

            dragSpringVisual ??= new DragSpringVisual(context.Camera.transform);
            dragSpringVisual.Show();
            Tick();

            message = "Moving";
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
        public bool TryBeginScriptedDrag(
            VoxelEntity entity,
            Vector3? anchorWorld,
            Transform target,
            Vector3 targetOffset,
            out string message)
        {
            End(); // a scripted grab always wins over whatever was held

            if (!EntityViewHelpers.TryGetInteractiveView(entity, out EntityView view))
            {
                message = "No movable body";
                return false;
            }

            if (EntityViewHelpers.IsProtected(entity))
            {
                message = "Protected";
                return false;
            }

            dragAnchorAtCenterOfMass = !anchorWorld.HasValue;

            Vector3 anchor;
            if (dragAnchorAtCenterOfMass)
            {
                // Only the visual and the hold distance read this; the server holds the body by the
                // centre of mass it computes itself.
                float3 centerLocal = EntityViewHelpers.EstimateCenterLocal(view);
                dragAnchorLocal = new Vector3(centerLocal.x, centerLocal.y, centerLocal.z);
                anchor = EntityViewHelpers.ToWorld(view, dragAnchorLocal);
            }
            else
            {
                anchor = anchorWorld.Value;
                float3 local = math.transform(
                    math.inverse(view.Data.transform),
                    new float3(anchor.x, anchor.y, anchor.z));
                dragAnchorLocal = new Vector3(local.x, local.y, local.z);
            }

            draggedEntity = entity;
            draggedBodyWasStatic = view.IsStatic;

            Transform cameraTransform = context.Camera.transform;

            // Kept current even though a scripted drag does not read it, so that handing the grab
            // back to the player mid-shot does not snap the body toward the camera.
            dragDistance = Mathf.Clamp(
                Vector3.Dot(anchor - cameraTransform.position, cameraTransform.forward),
                Tuning.MinimumDistance,
                Mathf.Max(Tuning.MinimumDistance, Tuning.MaximumDistance));

            scriptedDrag = true;
            scriptedDragTarget = target;
            scriptedDragTargetOffset = targetOffset;
            scriptedDragFallbackTarget = anchor + targetOffset;

            // Static bodies do not consume force commands. Same deal as the player drag: go dynamic
            // for the length of the grab, and restore the prior state in End.
            if (draggedBodyWasStatic)
            {
                context.Client?.SetEntityStatic(entity.PersistentGuid, false, context.WorldId);
            }

            dragSpringVisual ??= new DragSpringVisual(cameraTransform);
            dragSpringVisual.Show();
            Tick();

            message = $"Dragging {entity.name}";
            return true;
        }

        /// <summary>Ends whatever is held, player or scripted.</summary>
        public void End(bool announce = false)
        {
            bool wasDragging = draggedEntity != null;

            if (wasDragging && context.Client != null)
            {
                Guid128 guid = draggedEntity.PersistentGuid;
                context.Client.ReleaseDrag(guid, context.WorldId);
                if (draggedBodyWasStatic)
                {
                    // Freezing also zeroes the body's velocity on the server.
                    context.Client.SetEntityStatic(guid, true, context.WorldId);
                }
            }

            draggedEntity = null;
            draggedBodyWasStatic = false;
            dragAnchorAtCenterOfMass = false;
            scriptedDrag = false;
            scriptedDragTarget = null;
            dragSpringVisual?.Hide();

            if (announce && wasDragging)
            {
                context.Announce("Released");
            }
        }

        /// <summary>Ends only a drag the player holds. Leaves a scripted drag alone.</summary>
        public void EndPlayerDrag()
        {
            if (!scriptedDrag)
            {
                End();
            }
        }

        /// <summary>Ends a scripted drag. Leaves a drag the player is holding alone.</summary>
        public void EndScriptedDrag()
        {
            if (scriptedDrag)
            {
                End();
            }
        }

        /// <summary>
        /// Refreshes the held drag with the current target point. The server owns the spring: it
        /// computes the force every tick from the body's own pose and velocity, so this only has
        /// to say where the anchor should go. Sent every frame while dragging, which also keeps the
        /// drag alive across the server's timeout.
        /// </summary>
        public void Tick()
        {
            if (draggedEntity == null)
            {
                return;
            }

            EntityView view = EntityViewHelpers.ViewOf(draggedEntity);
            if (view == null || context.Client == null)
            {
                End();
                return;
            }

            Vector3 targetAnchorWorld = CurrentDragTargetWorld();
            Vector3 currentAnchorWorld = EntityViewHelpers.ToWorld(view, dragAnchorLocal);
            dragSpringVisual?.Update(currentAnchorWorld, targetAnchorWorld, context.Camera);

            context.Client.SetDrag(
                new DragCommand
                {
                    Entity = draggedEntity.PersistentGuid,
                    AnchorLocal = new float3(dragAnchorLocal.x, dragAnchorLocal.y, dragAnchorLocal.z),
                    AnchorAtCenterOfMass = (byte)(dragAnchorAtCenterOfMass ? 1 : 0),
                    TargetWorld = new float3(targetAnchorWorld.x, targetAnchorWorld.y, targetAnchorWorld.z),
                    Spring = Tuning.Spring,
                    Damping = Tuning.Damping,
                    MaxAcceleration = Tuning.MaximumAcceleration,
                },
                context.WorldId);
        }

        public void Dispose()
        {
            End();
            dragSpringVisual?.Dispose();
            dragSpringVisual = null;
        }

        /// <summary>
        /// Where the drag spring is pulling. The camera ray for a player drag; a scene point for a
        /// scripted one. A scripted target destroyed mid-shot falls back to the point captured at
        /// the start, so the grab holds instead of snapping to the world origin.
        /// </summary>
        private Vector3 CurrentDragTargetWorld()
        {
            if (!scriptedDrag)
            {
                return context.CenterCameraRay().GetPoint(dragDistance);
            }

            return scriptedDragTarget != null
                ? scriptedDragTarget.TransformPoint(scriptedDragTargetOffset)
                : scriptedDragFallbackTarget;
        }
    }
}
