using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using Voxelis;
using VoxelisX;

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
        /// <summary>One copied voxel, positioned relative to the picked voxel.</summary>
        public struct Voxel
        {
            public int3 Offset;
            public ushort BlockId;
            public short MetaData;
        }

        /// <summary>
        /// Refuse to copy anything larger than this. A paste re-checks every voxel for collisions
        /// each time the preview moves, so an unbounded copy (a streamed world entity, say) would
        /// stall the frame rather than fail visibly.
        /// </summary>
        public const int MaxVoxels = 65536;

        private static readonly List<int3> ScratchPositions = new();

        public Voxel[] Voxels { get; private set; }

        /// <summary>Hit face normal at pick time, in the source entity's local space.</summary>
        public int3 PickNormal { get; private set; } = new int3(0, 1, 0);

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
        /// Copies every solid voxel of <paramref name="source"/> into the buffer.
        /// </summary>
        /// <param name="anchor">The picked voxel, in source-local space. Becomes offset (0,0,0).</param>
        /// <param name="normal">The picked face normal, in source-local space.</param>
        /// <param name="message">Human-readable result, suitable for the HUD.</param>
        public bool TryCapture(VoxelEntity source, int3 anchor, int3 normal, out string message)
        {
            if (source == null)
            {
                message = "No entity";
                return false;
            }

            ScratchPositions.Clear();
            bool complete = source.CollectSolidVoxelPositions(ScratchPositions, MaxVoxels + 1);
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

            var copied = new Voxel[ScratchPositions.Count];
            int3 min = int.MaxValue;
            int3 max = int.MinValue;

            for (int i = 0; i < ScratchPositions.Count; i++)
            {
                int3 position = ScratchPositions[i];
                int3 offset = position - anchor;
                copied[i] = new Voxel
                {
                    Offset = offset,
                    BlockId = source.GetBlock(position).data,
                    MetaData = source.GetMeta(position).data
                };

                min = math.min(min, offset);
                max = math.max(max, offset);
            }

            Voxels = copied;
            PickNormal = math.all(normal == int3.zero) ? new int3(0, 1, 0) : normal;
            SourceName = source.name;
            BoundsMin = min;
            BoundsMax = max;
            Version++;

            message = $"Copied {source.name} ({copied.Length} voxels)";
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

        /// <summary>Applies a whole-turn rotation to a voxel offset.</summary>
        public static int3 Rotate(in int3x3 rotation, int3 offset)
        {
            return rotation.c0 * offset.x + rotation.c1 * offset.y + rotation.c2 * offset.z;
        }

        /// <summary>
        /// True when <paramref name="localVoxel"/> of <paramref name="space"/> is already taken —
        /// either by that entity's own blocks, or by any other entity overlapping it.
        /// </summary>
        /// <remarks>
        /// Cross-entity tests follow the engine's alien-read rule: sample the centre of the voxel
        /// (+0.5 on every axis), move that world point into the other entity's local space, and read
        /// the block it falls in. Rotated entities therefore occlude each other exactly the way the
        /// automata and physics see it.
        /// </remarks>
        public static bool IsOccupied(List<VoxelEntity> entities, VoxelEntity space, int3 localVoxel)
        {
            if (space == null)
            {
                return false;
            }

            if (!space.GetBlock(localVoxel).isEmpty)
            {
                return true;
            }

            if (entities == null || entities.Count <= 1)
            {
                return false;
            }

            Vector3 worldCentre = space.transform.TransformPoint(new Vector3(
                localVoxel.x + 0.5f,
                localVoxel.y + 0.5f,
                localVoxel.z + 0.5f));

            for (int i = 0; i < entities.Count; i++)
            {
                VoxelEntity other = entities[i];
                if (other == null || other == space)
                {
                    continue;
                }

                Vector3 otherLocal = other.transform.InverseTransformPoint(worldCentre);
                int3 otherVoxel = new int3(
                    (int)math.floor(otherLocal.x),
                    (int)math.floor(otherLocal.y),
                    (int)math.floor(otherLocal.z));

                if (!other.GetBlock(otherVoxel).isEmpty)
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
