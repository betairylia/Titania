using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using Voxelis;

namespace Titania
{
    /// <summary>
    /// Generates a finite, flat Titania terrain volume from one configurable block type.
    /// Height is the number of generated layers, starting at global voxel Y = 0.
    /// </summary>
    public class SuperflatWorld : VoxelEntity
    {
        [BurstCompile]
        public struct FillWorldSectorJob : IJob
        {
            public int3 sectorPos;
            public SectorHandle sector;
            public int height;
            public ushort blockId;

            public void Execute()
            {
                int sectorSize = Sector.SIZE_IN_BRICKS * Sector.SIZE_IN_BLOCKS;
                Block block = new Block(blockId);

                for (int x = 0; x < sectorSize; x++)
                {
                    for (int z = 0; z < sectorSize; z++)
                    {
                        for (int y = 0; y < sectorSize; y++)
                        {
                            int worldY = y + sectorPos.y * Sector.SECTOR_SIZE_IN_BLOCKS;
                            if (worldY < 0 || worldY >= height)
                            {
                                sector.SetBlock(x, y, z, Block.Empty);
                            }
                            else
                            {
                                sector.SetBlock(x, y, z, block);
                            }
                        }
                    }
                }
            }
        }

        [Header("World Size")]
        [Tooltip("Number of sectors to generate on each axis.")]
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
                        int3 sectorPos = new int3(x, y, z);
                        if (!Sectors.ContainsKey(sectorPos))
                        {
                            AddEmptySectorAt(sectorPos);
                        }

                        var job = new FillWorldSectorJob
                        {
                            sectorPos = sectorPos,
                            sector = Sectors[sectorPos],
                            height = height,
                            blockId = blockId
                        };

                        fillWorldJobs.Add(job.Schedule());
                    }
                }
            }

            JobHandle.CompleteAll(fillWorldJobs);
            fillWorldJobs.Dispose();

            int totalBricks = 0;
            foreach (var sector in Sectors)
            {
                totalBricks += sector.Value.NonEmptyBrickCount;
            }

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
