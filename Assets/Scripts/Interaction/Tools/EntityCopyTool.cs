using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using Caelix;
using Caelix.Client;
using Caelix.Utils;

namespace Titania.Interaction
{
    /// <summary>
    /// Copies a whole voxel entity and stamps it back into the world.
    ///
    /// Middle click copies the pointed entity, right click pastes it against the pointed face, and
    /// the drop and shoot keys spawn it in front of the camera. Those two keys work with any tool
    /// selected, so a copy taken here can be thrown without switching back.
    /// </summary>
    [CreateAssetMenu(menuName = "Titania/Interaction Tools/Entity Copy", fileName = "EntityCopy")]
    public sealed class EntityCopyTool : InteractionTool
    {
        [Header("Entity Copy")]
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

        // Upper bound on preview voxels. A copy denser than this inside the clip radius has its
        // preview pulled in to the nearest cells; the placement itself is never truncated.
        private const int MaxPastePreviewCells = 2000;

        private static readonly Color PasteColor = new(0.48f, 0.82f, 1.0f, 0.75f);
        private static readonly Color PasteRejectedColor = new(1.0f, 0.30f, 0.28f, 0.95f);
        private static readonly Color PasteDimmedColor = new(1.0f, 0.55f, 0.45f, 0.35f);

        private EntityClipboard clipboard;
        private VoxelWriteBatch batch;

        // Rotated payload offsets that survive the preview clip, cached so a large copy is swept
        // only when the copy or the face orientation changes — not on every cursor step.
        private List<int3> pasteVisibleOffsets;
        private bool[] pasteVisibleBlocked;
        private int pasteCacheVersion;
        private int3x3 pasteCacheRotation;
        private bool pasteCacheValid;
        private float pasteVisibleRadius;

        /// <summary>The single-slot entity copy buffer shared by the paste tool and the drop/shoot keys.</summary>
        public EntityClipboard Clipboard => clipboard;

        protected override void OnBound()
        {
            clipboard = new EntityClipboard();
            batch = new VoxelWriteBatch();
            pasteVisibleOffsets = new List<int3>();
            pasteVisibleBlocked = Array.Empty<bool>();
            pasteCacheVersion = -1;
            pasteCacheValid = false;
            pasteVisibleRadius = 1.0f;
        }

        public override void OnTick(bool selected, bool inputLive)
        {
            // Not gated on selection: the drop and shoot keys work with any tool selected.
            if (inputLive)
            {
                HandleCopySpawnInput();
            }
        }

        public override void OnLeftClick()
        {
            Context.Announce(clipboard.HasContent ? $"Holding {clipboard.SourceName}" : "MMB to copy");
        }

        public override void OnRightClick()
        {
            bool detached = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            PasteClipboard(detached);
        }

        public override void OnMiddleClick()
        {
            clipboard.TryBeginCapture(
                Context.Client,
                Context.WorldId,
                Context.HitTarget,
                Context.Hit,
                Context.HitNormal,
                CurrentViewAxis(),
                completed =>
                {
                    // The reply lands a frame or more later; the tool may be unbound by then.
                    Context?.InvalidateCursorPreview();
                    Context?.Announce(completed);
                },
                out string result);

            Context.Announce(result);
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
        public override bool BuildCursorPreview(VoxelCursorPreview preview)
        {
            if (!clipboard.HasContent)
            {
                return false;
            }

            // The turn follows the camera, so it belongs in the key: without it the preview would
            // keep a stale mesh when you walk round the target and the copy re-aims.
            int3 viewAxis = CurrentViewAxis();
            var key = new CursorPreviewKey(
                Context.HitTarget.GetEntityId(),
                Context.Hit,
                Context.HitNormal,
                1,
                CursorShape.Kind,
                1,
                clipboard.Version,
                viewAxis);

            if (!preview.BeginIfChanged(key))
            {
                return true;
            }

            int3 hitNormal = Context.HitNormal;
            int3 basePosition = Context.Hit + hitNormal;
            int3x3 rotation = VoxelPlacement.AlignedRotation(
                clipboard.PickNormal, clipboard.PickViewAxis, -hitNormal, viewAxis);
            IReadOnlyList<EntityView> views = Context.Views;
            EntityView hitView = Context.HitView;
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
                    views, hitView, basePosition + pasteVisibleOffsets[i]);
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
                preview.Add(position, color);
            }

            preview.Build();
            return true;
        }

        /// <summary>
        /// Spawns the copy buffer as a free dynamic entity in front of the camera, world-axis
        /// aligned, with the picked voxel sitting on the camera ray. A non-zero
        /// <paramref name="launchSpeed"/> throws it along that ray instead of dropping it.
        /// </summary>
        public void SpawnFromCamera(float launchSpeed)
        {
            if (!clipboard.HasContent)
            {
                Context.Announce("Nothing copied");
                return;
            }

            CaelixClient client = Context.Client;
            if (client == null)
            {
                return;
            }

            Ray cameraRay = Context.CenterCameraRay();
            float3 spawnPoint = (float3)(cameraRay.origin + cameraRay.direction * copySpawnDistance);
            var pose = new RigidTransform(
                quaternion.identity,
                spawnPoint - (float3)DetachedEntities.BlockPosition - 0.5f);

            Guid128 guid = Context.NewGuid();
            Context.SpawnEntity(guid, pose, isStatic: false, $"{clipboard.SourceName} (Copy)");

            FillRecordsFromClipboard(DetachedEntities.BlockPosition, VoxelPlacement.Identity);
            client.WriteVoxels(guid, batch.Records, WriteVoxelsFlags.WriteMeta, Context.WorldId);

            if (launchSpeed > 0.0f)
            {
                client.AddForce(
                    VoxelBodyForceCommand.Force(
                        guid,
                        (float3)cameraRay.direction * launchSpeed,
                        VoxelBodyForceMode.VelocityChange),
                    Context.WorldId);
                Context.Announce($"Shot {clipboard.SourceName}");
                return;
            }

            Context.Announce($"Dropped {clipboard.SourceName}");
        }

        private void HandleCopySpawnInput()
        {
            if (dropCopyKey != KeyCode.None && Input.GetKeyDown(dropCopyKey))
            {
                SpawnFromCamera(0.0f);
            }

            if (shootCopyKey != KeyCode.None && Input.GetKeyDown(shootCopyKey))
            {
                SpawnFromCamera(copyShootSpeed);
            }
        }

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
                Context.Announce("Nothing copied");
                return;
            }

            EntityView hitView = Context.HitView;
            CaelixClient client = Context.Client;
            if (hitView == null || client == null)
            {
                return;
            }

            int3 basePosition = Context.Hit + Context.HitNormal;
            int3x3 rotation = CurrentPasteRotation();
            VoxelRecord[] voxels = clipboard.Voxels;
            IReadOnlyList<EntityView> views = Context.Views;

            for (int i = 0; i < voxels.Length; i++)
            {
                int3 position = basePosition + VoxelPlacement.Rotate(rotation, voxels[i].Position);
                if (VoxelPlacement.IsOccupied(views, hitView, position))
                {
                    Context.Announce("Blocked");
                    return;
                }
            }

            if (detached)
            {
                // Frozen on arrival, as a free-floating copy that immediately falls apart against
                // whatever it was aligned to is almost never what the placement was aiming for.
                Guid128 guid = Context.NewGuid();
                Context.SpawnEntity(
                    guid,
                    DetachedEntities.Pose(hitView, basePosition),
                    isStatic: true,
                    $"{clipboard.SourceName} (Copy)");

                FillRecordsFromClipboard(DetachedEntities.BlockPosition, rotation);
                client.WriteVoxels(guid, batch.Records, WriteVoxelsFlags.WriteMeta, Context.WorldId);
                Context.Announce($"Pasted {clipboard.SourceName} (detached)");
                return;
            }

            FillRecordsFromClipboard(basePosition, rotation);
            client.WriteVoxels(
                Context.HitTarget.PersistentGuid,
                batch.Records,
                WriteVoxelsFlags.AllOrNothing | WriteVoxelsFlags.WriteMeta,
                Context.WorldId);
            Context.Announce($"Pasted {clipboard.SourceName}");
        }

        /// <summary>
        /// Fills the write batch with the whole copy buffer, placed at <paramref name="origin"/>
        /// and turned by <paramref name="rotation"/>. Writes nothing; the caller sends the batch.
        /// </summary>
        private void FillRecordsFromClipboard(int3 origin, int3x3 rotation)
        {
            VoxelRecord[] voxels = clipboard.Voxels;
            batch.Clear();
            for (int i = 0; i < voxels.Length; i++)
            {
                int3 position = origin + VoxelPlacement.Rotate(rotation, voxels[i].Position);
                batch.Add(position, voxels[i].Block, voxels[i].Meta);
            }
        }

        /// <summary>
        /// The grid axis of the pointed face that currently reads as up on screen. Both the copy and
        /// the paste read it, so a copy can be re-aimed at the camera the way it looked when taken.
        /// </summary>
        private int3 CurrentViewAxis()
        {
            Transform cameraTransform = Context.Camera.transform;
            return VoxelPlacement.ViewAxisInLocalSpace(
                Context.HitTarget.transform,
                cameraTransform.up,
                cameraTransform.forward,
                Context.HitNormal);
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
                -Context.HitNormal,
                CurrentViewAxis());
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
            VoxelRecord[] voxels = clipboard.Voxels;

            for (int i = 0; i < voxels.Length; i++)
            {
                int3 offset = VoxelPlacement.Rotate(rotation, voxels[i].Position);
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

        private void Reset()
        {
            SetPresentationDefaults(
                "Entity Copy",
                "Entity-Copy",
                "TAB\nMMB\nRMB\nSHIFT + RMB\nU / I",
                "NEXT TOOL\nCOPY ENTITY\nPASTE\nPASTE (DETACHED)\nDROP / SHOOT");
        }
    }
}
