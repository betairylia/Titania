using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using Caelix;

namespace Titania
{
    /// <summary>
    /// Generates a finite, flat Titania terrain volume from one configurable block type.
    /// Height is the number of generated layers, starting at global voxel Y = 0.
    /// </summary>
    public class SuperflatWorld : VoxelEntity
    {
        [BurstCompile]
        public struct FillRegionJob : IJob
        {
            /// <summary>The region to fill. Positions below are entity-local.</summary>
            public VoxelRegion region;
            public int height;
            public ushort blockId;

            public void Execute()
            {
                int regionSize = VoxelRegion.SizeInBlocks;
                int3 origin = region.Origin;
                Block block = new Block(blockId);

                for (int x = 0; x < regionSize; x++)
                {
                    for (int z = 0; z < regionSize; z++)
                    {
                        for (int y = 0; y < regionSize; y++)
                        {
                            int3 p = origin + new int3(x, y, z);
                            int worldY = p.y;
                            if (worldY < 0 || worldY >= height)
                            {
                                region.SetBlock(p, Block.Empty);
                            }
                            else
                            {
                                region.SetBlock(p, block);
                            }
                        }
                    }
                }
            }
        }

        [Header("World Size")]
        [Tooltip("Number of regions to generate on each axis.")]
        public Vector3Int numSectors = Vector3Int.one;

        [Header("Terrain")]
        [Tooltip("Number of solid block layers to generate, starting at global voxel Y = 0.")]
        [SerializeField, Min(0)] private int height = 64;

        [Tooltip("Block ID for every generated voxel. Enter the ushort ID directly, for example 32768 for STONE.")]
        [SerializeField] private ushort blockId = 32768;

        private void Start()
        {
            Initialize();
        }

        [ContextMenu("Initialize")]
        public void Initialize()
        {
            NativeList<JobHandle> fillWorldJobs = new NativeList<JobHandle>(Allocator.Temp);

            for (int x = 0; x < numSectors.x; x++)
            {
                for (int z = 0; z < numSectors.z; z++)
                {
                    for (int y = 0; y < numSectors.y; y++)
                    {
                        int3 regionPos = new int3(x, y, z);
                        EnsureRegion(regionPos);
                        if (!TryOpenRegion(regionPos, out VoxelRegion region))
                        {
                            continue;
                        }

                        var job = new FillRegionJob
                        {
                            region = region,
                            height = height,
                            blockId = blockId
                        };

                        fillWorldJobs.Add(job.Schedule());
                    }
                }
            }

            JobHandle.CompleteAll(fillWorldJobs);
            fillWorldJobs.Dispose();

            int totalBricks = AllocatedBrickCount;

            Debug.Log($"Generated superflat world: {totalBricks} bricks ({totalBricks * 2 / 1024} MiB).", this);
        }

        private void OnValidate()
        {
            numSectors.x = math.max(0, numSectors.x);
            numSectors.y = math.max(0, numSectors.y);
            numSectors.z = math.max(0, numSectors.z);
            height = math.max(0, height);
        }
    }
}
