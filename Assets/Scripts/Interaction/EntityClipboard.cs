using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using Caelix;
using Caelix.Client;

namespace Titania.Interaction
{
    /// <summary>
    /// A single-slot copy buffer for whole voxel entities.
    ///
    /// The buffer stores voxels as offsets from the voxel that was picked, together with the face
    /// normal it was picked by. That pair is what lets a paste reproduce the original relationship
    /// with a surface: the picked voxel lands against the face you point at, and the payload is
    /// turned so the picked face still points out of that surface.
    ///
    /// Blocks and their Meta side-table values are copied; nothing else (physics state, name,
    /// persistent GUID) travels with a copy — a paste always makes a fresh entity or fresh voxels.
    /// </summary>
    public sealed class EntityClipboard
    {
        /// <summary>
        /// Refuse to copy anything larger than this. A paste re-checks every voxel for collisions
        /// each time the preview moves, so an unbounded copy (a streamed world entity, say) would
        /// stall the frame rather than fail visibly.
        /// </summary>
        public const int MaxVoxels = TitaniaNetTypes.MaxVoxelRecords;

        private static readonly List<int3> ScratchPositions = new();

        // Bumped by every capture. A reply that does not carry the newest id lost the race and is
        // dropped, so a second copy started before the first reply arrives always wins.
        private int pendingCaptureId;

        /// <summary>
        /// The copied voxels. <see cref="VoxelRecord.Position"/> is the offset from the picked voxel.
        /// </summary>
        public VoxelRecord[] Voxels { get; private set; }

        /// <summary>Hit face normal at pick time, in the source entity's local space.</summary>
        public int3 PickNormal { get; private set; } = new int3(0, 1, 0);

        /// <summary>
        /// The grid axis, perpendicular to <see cref="PickNormal"/>, that pointed away from the
        /// camera at pick time — in the source entity's local space. Seating the picked face against
        /// a surface still leaves four possible turns about that surface's normal; re-aiming this
        /// axis at the camera's current heading is what picks one, so a copy keeps the face it was
        /// showing you instead of landing at whichever turn the maths happened to produce.
        /// </summary>
        public int3 PickViewAxis { get; private set; } = new int3(0, 0, 1);

        /// <summary>Name of the entity the copy came from, for HUD messages.</summary>
        public string SourceName { get; private set; } = string.Empty;

        /// <summary>Bumped on every successful copy, so previews know their cached mesh is stale.</summary>
        public int Version { get; private set; }

        public bool HasContent => Voxels != null && Voxels.Length > 0;

        public int Count => Voxels?.Length ?? 0;

        /// <summary>Offset bounds of the payload, inclusive. Only meaningful when copied.</summary>
        public int3 BoundsMin { get; private set; }

        public int3 BoundsMax { get; private set; }

        /// <summary>
        /// Starts a copy of every solid voxel of <paramref name="source"/>. Blocks are pre-checked on
        /// the client replica; the voxels and their Meta come back from the server through
        /// <see cref="TitaniaNetTypes.QueryEntityVoxels"/>, because Meta is not replicated.
        /// </summary>
        /// <param name="anchor">The picked voxel, in source-local space. Becomes offset (0,0,0).</param>
        /// <param name="normal">The picked face normal, in source-local space.</param>
        /// <param name="viewAxis">
        /// Source-local grid axis pointing away from the camera, perpendicular to
        /// <paramref name="normal"/>. See <see cref="PickViewAxis"/>.
        /// </param>
        /// <param name="onCompleted">Runs when the reply arrives, with a HUD message. Not called when this method returns false.</param>
        /// <param name="message">Human-readable result, suitable for the HUD.</param>
        /// <returns>False when the copy was refused before sending; <paramref name="message"/> says why.</returns>
        public bool TryBeginCapture(
            CaelixClient client,
            ushort worldId,
            VoxelEntity source,
            int3 anchor,
            int3 normal,
            int3 viewAxis,
            Action<string> onCompleted,
            out string message)
        {
            if (client == null || source == null || source.View == null)
            {
                message = "No entity";
                return false;
            }

            ScratchPositions.Clear();
            bool complete = source.View.Data.CollectSolidVoxelPositions(ScratchPositions, MaxVoxels + 1);
            if (!complete || ScratchPositions.Count > MaxVoxels)
            {
                message = $"Too large to copy (> {MaxVoxels} voxels)";
                return false;
            }

            if (ScratchPositions.Count == 0)
            {
                message = "Entity is empty";
                return false;
            }

            string sourceName = source.name;
            int captureId = ++pendingCaptureId;
            int3 pickNormal = math.all(normal == int3.zero) ? new int3(0, 1, 0) : normal;
            int3 pickViewAxis = math.all(viewAxis == int3.zero) ? new int3(0, 0, 1) : viewAxis;

            client.QueryEntityVoxels(source.PersistentGuid, anchor, MaxVoxels, (reply, records) =>
            {
                if (captureId != pendingCaptureId)
                {
                    return; // a newer copy superseded this one
                }

                if (reply.Complete == 0 || records.Length == 0)
                {
                    onCompleted?.Invoke("Copy failed");
                    return;
                }

                int3 min = int.MaxValue;
                int3 max = int.MinValue;
                for (int i = 0; i < records.Length; i++)
                {
                    min = math.min(min, records[i].Position);
                    max = math.max(max, records[i].Position);
                }

                Voxels = records;
                PickNormal = pickNormal;
                PickViewAxis = pickViewAxis;
                SourceName = sourceName;
                BoundsMin = min;
                BoundsMax = max;
                Version++;

                onCompleted?.Invoke($"Copied {sourceName} ({records.Length} voxels)");
            }, worldId);

            message = $"Copying {sourceName}";
            return true;
        }

        public void Clear()
        {
            Voxels = null;
            SourceName = string.Empty;
            Version++;
        }
    }

    /// <summary>
    /// Grid maths shared by the shaped stamp tool and the entity paste tool: whole-turn rotations
    /// between face normals, and the cross-entity occupancy test.
    /// </summary>
    public static class VoxelPlacement
    {
        /// <summary>
        /// Builds the whole-turn rotation that takes <paramref name="from"/> onto
        /// <paramref name="to"/>. Both must be axis vectors; the result is always exactly
        /// representable on the voxel grid, so rotated offsets stay integral.
        /// </summary>
        public static int3x3 RotationBetween(int3 from, int3 to)
        {
            if (math.all(from == to) || math.all(from == int3.zero) || math.all(to == int3.zero))
            {
                return Identity;
            }

            Quaternion turn = Quaternion.FromToRotation(
                new Vector3(from.x, from.y, from.z),
                new Vector3(to.x, to.y, to.z));

            int3x3 rotation = new int3x3(
                RoundAxis(turn * Vector3.right),
                RoundAxis(turn * Vector3.up),
                RoundAxis(turn * Vector3.forward));

            // A non-axis result would shear the payload off the grid. That should not happen for
            // axis inputs, but a degenerate quaternion is cheaper to reject than to debug.
            return IsAxisAligned(rotation) ? rotation : Identity;
        }

        public static readonly int3x3 Identity = new int3x3(
            new int3(1, 0, 0), new int3(0, 1, 0), new int3(0, 0, 1));

        /// <summary>
        /// Picks the whole-turn rotation that both seats a face and keeps an orientation.
        ///
        /// <see cref="RotationBetween"/> only constrains the normal, which leaves four turns about
        /// it — that is the arbitrary spin a paste would otherwise inherit. This chooses among those
        /// four the one that best carries <paramref name="fromViewAxis"/> onto
        /// <paramref name="toViewAxis"/>, so a copy lands facing the way it faced when it was taken.
        /// Both view axes must be perpendicular to their own normal.
        /// </summary>
        public static int3x3 AlignedRotation(int3 fromNormal, int3 fromViewAxis, int3 toNormal, int3 toViewAxis)
        {
            int3x3 best = RotationBetween(fromNormal, toNormal);
            int bestScore = Dot(Rotate(best, fromViewAxis), toViewAxis);
            int3x3 candidate = best;

            // Three more quarter turns about the seated normal; together with the start they are
            // every rotation that keeps the picked face where it is.
            for (int turn = 0; turn < 3; turn++)
            {
                candidate = SpinQuarterTurn(toNormal, candidate);
                int score = Dot(Rotate(candidate, fromViewAxis), toViewAxis);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = candidate;
                }
            }

            return best;
        }

        /// <summary>
        /// The grid axis perpendicular to <paramref name="normal"/> that currently reads as "up on
        /// screen" within that face's plane, expressed in <paramref name="space"/>'s local frame.
        ///
        /// Screen up is the reference rather than the view direction because it stays meaningful
        /// exactly where the view direction stops being so. Looking straight at a face — the normal
        /// way to pick one — the view direction is almost parallel to the normal, so its in-plane
        /// part is nearly zero and snaps at random; screen up is still a clean in-plane heading, and
        /// it is what "the way the part looked" actually means to the player.
        /// </summary>
        /// <param name="worldForward">
        /// Fallback, used only when screen up runs along the normal. The two are perpendicular, so
        /// they can never collapse together.
        /// </param>
        public static int3 ViewAxisInLocalSpace(
            Transform space,
            Vector3 worldScreenUp,
            Vector3 worldForward,
            int3 normal)
        {
            if (space == null)
            {
                return new int3(0, 0, 1);
            }

            Vector3 heading = FlattenOntoFace(space.InverseTransformDirection(worldScreenUp), normal);
            if (heading.sqrMagnitude < 1e-4f)
            {
                heading = FlattenOntoFace(space.InverseTransformDirection(worldForward), normal);
            }

            return SnapToAxis(heading);
        }

        private static Vector3 FlattenOntoFace(Vector3 direction, int3 normal)
        {
            // The normal is always a grid axis, so removing its component is a component wipe.
            if (normal.x != 0) direction.x = 0.0f;
            if (normal.y != 0) direction.y = 0.0f;
            if (normal.z != 0) direction.z = 0.0f;
            return direction;
        }

        private static int3 SnapToAxis(Vector3 direction)
        {
            float x = Mathf.Abs(direction.x);
            float y = Mathf.Abs(direction.y);
            float z = Mathf.Abs(direction.z);

            if (x >= y && x >= z && x > 0.0f) return new int3(direction.x > 0.0f ? 1 : -1, 0, 0);
            if (y >= z && y > 0.0f) return new int3(0, direction.y > 0.0f ? 1 : -1, 0);
            if (z > 0.0f) return new int3(0, 0, direction.z > 0.0f ? 1 : -1);
            return new int3(0, 0, 1);
        }

        // Rodrigues at 90 degrees collapses to cross(axis, v) + axis * dot(axis, v), which stays
        // exact in integers for an axis vector — so the payload never drifts off the grid.
        private static int3x3 SpinQuarterTurn(int3 axis, int3x3 rotation)
        {
            return new int3x3(
                QuarterTurn(axis, rotation.c0),
                QuarterTurn(axis, rotation.c1),
                QuarterTurn(axis, rotation.c2));
        }

        private static int3 QuarterTurn(int3 axis, int3 v)
        {
            int3 cross = new int3(
                axis.y * v.z - axis.z * v.y,
                axis.z * v.x - axis.x * v.z,
                axis.x * v.y - axis.y * v.x);

            return cross + axis * Dot(axis, v);
        }

        private static int Dot(int3 a, int3 b)
        {
            return a.x * b.x + a.y * b.y + a.z * b.z;
        }

        /// <summary>Applies a whole-turn rotation to a voxel offset.</summary>
        public static int3 Rotate(in int3x3 rotation, int3 offset)
        {
            return rotation.c0 * offset.x + rotation.c1 * offset.y + rotation.c2 * offset.z;
        }

        /// <summary>
        /// True when <paramref name="localVoxel"/> of <paramref name="space"/> is already taken —
        /// either by that view's own blocks, or by any other view overlapping it.
        /// </summary>
        /// <remarks>
        /// Every read is on the client replica, which is what the tools may see. Cross-entity tests
        /// follow the engine's alien-read rule: sample the centre of the voxel (+0.5 on every axis),
        /// move that world point into the other view's local space with its replicated pose, and
        /// read the block it falls in. Rotated entities therefore occlude each other exactly the way
        /// the automata and physics see it.
        /// </remarks>
        public static bool IsOccupied(IReadOnlyList<EntityView> views, EntityView space, int3 localVoxel)
        {
            if (space == null)
            {
                return false;
            }

            if (!space.Data.GetBlock(localVoxel).isEmpty)
            {
                return true;
            }

            if (views == null || views.Count <= 1)
            {
                return false;
            }

            float3 worldCentre = math.transform(space.Data.transform, (float3)localVoxel + 0.5f);

            for (int i = 0; i < views.Count; i++)
            {
                EntityView other = views[i];
                if (other == null || other == space)
                {
                    continue;
                }

                float3 otherLocal = math.transform(math.inverse(other.Data.transform), worldCentre);
                int3 otherVoxel = (int3)math.floor(otherLocal);

                if (!other.Data.GetBlock(otherVoxel).isEmpty)
                {
                    return true;
                }
            }

            return false;
        }

        private static int3 RoundAxis(Vector3 axis)
        {
            return new int3(
                Mathf.RoundToInt(axis.x),
                Mathf.RoundToInt(axis.y),
                Mathf.RoundToInt(axis.z));
        }

        private static bool IsAxisAligned(int3x3 rotation)
        {
            return IsUnitAxis(rotation.c0) && IsUnitAxis(rotation.c1) && IsUnitAxis(rotation.c2);
        }

        private static bool IsUnitAxis(int3 v)
        {
            return math.abs(v.x) + math.abs(v.y) + math.abs(v.z) == 1;
        }
    }
}
