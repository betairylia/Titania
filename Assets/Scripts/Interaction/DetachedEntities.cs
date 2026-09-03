using Unity.Mathematics;
using Caelix;
using Caelix.Client;

namespace Titania.Interaction
{
    /// <summary>
    /// Where a detached entity keeps its voxels, and the pose that puts them back where the player
    /// pointed. Shared by every tool that spawns a free-standing copy.
    /// </summary>
    public static class DetachedEntities
    {
        // Detached single-voxel entities put their voxel at the centre of their first sector rather
        // than at local (0,0,0). The origin is a sector corner, where the voxel touches the corner of
        // eight sectors at once; sitting in the middle keeps the whole Moore neighbourhood inside one
        // allocated sector. The entity transform is offset to compensate, so the voxel still appears
        // exactly where it was placed.
        public static readonly int3 BlockPosition =
            new int3(Sector.SECTOR_SIZE_IN_BLOCKS / 2);

        /// <summary>
        /// The pose a detached entity needs so that <see cref="BlockPosition"/> in its
        /// own space lands on <paramref name="targetBlockPosition"/> in the target's space. Entity
        /// scale is exactly 1 by engine contract, so this is a rotation plus a shifted origin.
        /// </summary>
        public static RigidTransform Pose(EntityView target, int3 targetBlockPosition)
        {
            RigidTransform t = target.Data.transform;
            float3 local = (float3)(targetBlockPosition - BlockPosition);
            return new RigidTransform(t.rot, math.transform(t, local));
        }
    }
}
