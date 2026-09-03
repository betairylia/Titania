using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using Caelix;
using Caelix.Client;

namespace Titania.Interaction
{
    /// <summary>
    /// Reads on the client replica that more than one tool needs: the view behind an entity, its
    /// protection state, its frame, and the centroid the drag spring holds it by.
    /// </summary>
    public static class EntityViewHelpers
    {
        private static readonly List<int3> centerScratch = new();

        public static EntityView ViewOf(VoxelEntity entity) => entity != null ? entity.View : null;

        /// <summary>
        /// Protection as the replica reports it. The component flag is the fallback, which keeps
        /// authored entities protected in the frames before their spawn message arrives.
        /// </summary>
        public static bool IsProtected(VoxelEntity entity)
        {
            EntityView view = ViewOf(entity);
            return view != null ? view.IsProtected : entity != null && entity.IsProtected;
        }

        public static Vector3 ToWorld(EntityView view, Vector3 local)
        {
            float3 world = math.transform(view.Data.transform, new float3(local.x, local.y, local.z));
            return new Vector3(world.x, world.y, world.z);
        }

        /// <summary>
        /// The replicated view of an entity that can be dragged or frozen: it must exist and carry
        /// a body.
        /// </summary>
        public static bool TryGetInteractiveView(VoxelEntity entity, out EntityView view)
        {
            view = ViewOf(entity);
            if (view != null && view.HasBody)
            {
                return true;
            }

            view = null;
            Debug.Log("The targeted voxel entity does not have an enabled VoxelBody.", entity);
            return false;
        }

        /// <summary>
        /// The centroid of a view's solid voxels, in its own frame. Only an estimate of the centre
        /// of mass — it ignores per-voxel density — and it is used for the spring visual and the
        /// hold distance only; the server holds the body by the real centre of mass.
        /// </summary>
        public static float3 EstimateCenterLocal(EntityView view)
        {
            centerScratch.Clear();
            view.Data.CollectSolidVoxelPositions(centerScratch);
            if (centerScratch.Count == 0)
            {
                return new float3(0.5f, 0.5f, 0.5f);
            }

            double3 sum = double3.zero;
            for (int i = 0; i < centerScratch.Count; i++)
            {
                int3 position = centerScratch[i];
                sum += new double3(position.x, position.y, position.z);
            }

            double3 mean = sum / centerScratch.Count;
            return new float3((float)mean.x, (float)mean.y, (float)mean.z) + 0.5f;
        }
    }
}
