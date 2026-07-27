using System;
using System.Runtime.CompilerServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using Voxelis;

namespace Titania
{
    /// <summary>
    /// A large, finite world intended to show VoxelisX at landscape scale.
    ///
    /// The world is centred around this entity on X/Z. It combines broad terrain, an ocean and river,
    /// procedural forests, a ring of hollow crystal towers, and an elevated skyway which crosses the
    /// entire map. Every feature is a pure function of world position and seed, so sector jobs can run
    /// independently and the same settings always produce the same world.
    /// </summary>
    [AddComponentMenu("Titania/Worlds/Horizon Showcase World")]
    [DisallowMultipleComponent]
    public sealed class HorizonShowcaseWorld : VoxelEntity
    {
        public enum TerrainFillMode
        {
            /// <summary>
            /// Stores only a configurable shell below the surface. It looks identical from outside and
            /// lets very large worlds spend their memory on visible distance.
            /// </summary>
            SurfaceShell,

            /// <summary>
            /// Fills every terrain column down to the bottom of the generated volume. Use this as the
            /// storage/voxel-count stress test.
            /// </summary>
            SolidToWorldFloor
        }

        private const int SectorSize = Sector.SECTOR_SIZE_IN_BLOCKS;

        [Header("World Footprint")]
        [Tooltip("World dimensions in 128-voxel sectors. The default is 2,048 x 384 x 2,048 voxels.")]
        public Vector3Int sizeInSectors = new Vector3Int(16, 3, 16);

        [Tooltip("Changing the seed moves every natural feature while preserving the overall composition.")]
        public int seed = 0x54495441; // "TITA"

        [Tooltip("Generate automatically when entering Play mode.")]
        public bool generateOnStart = true;

        [Header("Terrain")]
        [Tooltip("Sea height in local voxel coordinates.")]
        [Min(1)]
        public int seaLevel = 96;

        [Tooltip("Maximum mountain relief above the rolling landscape.")]
        [Min(1f)]
        public float mountainRelief = 132f;

        [Tooltip("Scales the horizontal size of terrain, river, forest, and architecture features.")]
        [Range(0.35f, 3f)]
        public float featureScale = 1f;

        [Tooltip("A surface shell renders like solid terrain while using much less memory. Solid mode fills to Y=0.")]
        public TerrainFillMode terrainFill = TerrainFillMode.SurfaceShell;

        [Tooltip("Voxel depth retained below the terrain when Surface Shell is selected.")]
        [Range(8, 128)]
        public int surfaceShellDepth = 40;

        [Header("Showcase Features")]
        public bool generateOceanAndRiver = true;
        public bool generateForests = true;
        public bool generateCrystalCrown = true;
        public bool generateSkyway = true;

        [Header("Benchmark")]
        [Tooltip("Initial brick storage reserved per sector. Higher values reduce resizing during generation at the cost of unused capacity.")]
        [Range(1, 1024)]
        public int initialBrickCapacity = 192;

        [Tooltip("Number of sectors claimed by each worker batch. One gives the best load balancing for varied terrain.")]
        [Range(1, 16)]
        public int jobBatchSize = 1;

        [Tooltip("Shows generated dimensions, voxel writes, storage, generation time, and live FPS.")]
        public bool showBenchmarkHud = true;

        private bool generationStarted;
        private bool generationComplete;
        private GenerationReport report;
        private float smoothedFrameTime = 1f / 60f;
        private float nextHudRefresh;
        private string hudText;
        private GUIStyle hudStyle;

        private struct SectorGenerationStats
        {
            public long VoxelWrites;
            public int TerrainColumns;
            public int MinTerrainHeight;
            public int MaxTerrainHeight;
        }

        private struct GenerationReport
        {
            public int SectorCount;
            public int3 SizeInBlocks;
            public long VoxelWrites;
            public int BrickCount;
            public ulong HostMemoryKB;
            public double Seconds;
            public int MinTerrainHeight;
            public int MaxTerrainHeight;
        }

        private void Start()
        {
            if (generateOnStart)
            {
                Generate();
            }
        }

        private void Update()
        {
            float dt = math.max(Time.unscaledDeltaTime, 0.0001f);
            smoothedFrameTime = math.lerp(smoothedFrameTime, dt, 0.06f);

            if (generationComplete && Time.unscaledTime >= nextHudRefresh)
            {
                nextHudRefresh = Time.unscaledTime + 0.25f;
                RefreshHudText();
            }
        }

        private void OnValidate()
        {
            sizeInSectors = new Vector3Int(
                Mathf.Max(1, sizeInSectors.x),
                Mathf.Max(1, sizeInSectors.y),
                Mathf.Max(1, sizeInSectors.z));
            seaLevel = Mathf.Max(1, seaLevel);
            mountainRelief = Mathf.Max(1f, mountainRelief);
            featureScale = Mathf.Clamp(featureScale, 0.35f, 3f);
            surfaceShellDepth = Mathf.Clamp(surfaceShellDepth, 8, 128);
            initialBrickCapacity = Mathf.Clamp(initialBrickCapacity, 1, 1024);
            jobBatchSize = Mathf.Clamp(jobBatchSize, 1, 16);
        }

        [ContextMenu("Generate Horizon World")]
        public void Generate()
        {
            if (!Application.isPlaying)
            {
                Debug.LogWarning(
                    $"{nameof(HorizonShowcaseWorld)} generates native voxel storage in Play mode. " +
                    "Enter Play mode or leave Generate On Start enabled.",
                    this);
                return;
            }

            if (generationStarted || Sectors.Count > 0)
            {
                Debug.LogWarning(
                    $"{nameof(HorizonShowcaseWorld)} already contains sectors. " +
                    "Restart Play mode before regenerating with different settings.",
                    this);
                return;
            }

            OnValidate();
            generationStarted = true;

            int3 sectorCount = new int3(sizeInSectors.x, sizeInSectors.y, sizeInSectors.z);
            long totalSectorCount64 = (long)sectorCount.x * sectorCount.y * sectorCount.z;
            if (totalSectorCount64 > int.MaxValue)
            {
                generationStarted = false;
                throw new InvalidOperationException(
                    $"Requested world contains {totalSectorCount64:N0} sectors, which exceeds the job index limit.");
            }

            int totalSectorCount = (int)totalSectorCount64;
            int3 firstSector = new int3(-(sectorCount.x / 2), 0, -(sectorCount.z / 2));
            int3 worldMin = firstSector * SectorSize;
            int3 worldMaxExclusive = (firstSector + sectorCount) * SectorSize;
            float2 worldCenter = new float2(
                (worldMin.x + worldMaxExclusive.x) * 0.5f,
                (worldMin.z + worldMaxExclusive.z) * 0.5f);
            int worldCeiling = worldMaxExclusive.y;
            int clampedSeaLevel = math.clamp(seaLevel, worldMin.y + 2, worldCeiling - 2);
            float minHorizontalSpan = math.min(
                worldMaxExclusive.x - worldMin.x,
                worldMaxExclusive.z - worldMin.z);

            NativeArray<int3> sectorPositions = default;
            NativeArray<SectorHandle> sectorHandles = default;
            NativeArray<SectorGenerationStats> sectorStats = default;
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();

            try
            {
                sectorPositions = new NativeArray<int3>(
                    totalSectorCount,
                    Allocator.TempJob,
                    NativeArrayOptions.UninitializedMemory);
                sectorHandles = new NativeArray<SectorHandle>(
                    totalSectorCount,
                    Allocator.TempJob,
                    NativeArrayOptions.UninitializedMemory);
                sectorStats = new NativeArray<SectorGenerationStats>(
                    totalSectorCount,
                    Allocator.TempJob,
                    NativeArrayOptions.UninitializedMemory);

                int index = 0;
                for (int sy = 0; sy < sectorCount.y; sy++)
                {
                    for (int sz = 0; sz < sectorCount.z; sz++)
                    {
                        for (int sx = 0; sx < sectorCount.x; sx++)
                        {
                            int3 sectorPosition = firstSector + new int3(sx, sy, sz);
                            SectorHandle sector = SectorHandle.AllocEmpty(initialBrickCapacity);
                            AddSectorAt(sectorPosition, sector);
                            sectorPositions[index] = sectorPosition;
                            sectorHandles[index] = sector;
                            index++;
                        }
                    }
                }

                var generationJob = new GenerateWorldJob
                {
                    SectorPositions = sectorPositions,
                    SectorHandles = sectorHandles,
                    Stats = sectorStats,
                    WorldMin = worldMin,
                    WorldMaxExclusive = worldMaxExclusive,
                    WorldCenter = worldCenter,
                    SeedOffset = SeedToOffset(seed),
                    Seed = seed,
                    SeaLevel = clampedSeaLevel,
                    MountainRelief = mountainRelief,
                    FeatureScale = featureScale,
                    CrownRadius = math.max(56f, minHorizontalSpan * 0.225f),
                    EdgeFadeDistance = math.clamp(minHorizontalSpan * 0.12f, 64f, 360f),
                    SurfaceShellDepth = surfaceShellDepth,
                    FillToWorldFloor = terrainFill == TerrainFillMode.SolidToWorldFloor ? (byte)1 : (byte)0,
                    GenerateWater = generateOceanAndRiver ? (byte)1 : (byte)0,
                    GenerateForests = generateForests ? (byte)1 : (byte)0,
                    GenerateCrown = generateCrystalCrown ? (byte)1 : (byte)0,
                    GenerateSkyway = generateSkyway ? (byte)1 : (byte)0,

                    Stone = Blocks.STONE.id,
                    Dirt = Blocks.DIRT.id,
                    Meadow = Blocks.PC15.id,
                    ForestLeaf = Blocks.PC4.id,
                    ForestLeafLight = Blocks.PC8.id,
                    Trunk = Blocks.PC19.id,
                    Sand = Blocks.PC5.id,
                    Mesa = Blocks.PC11.id,
                    Snow = Blocks.PC6.id,
                    Water = Blocks.M_2X.id,
                    CrystalDark = Blocks.PC25.id,
                    CrystalLight = Blocks.PC18.id,
                    Skyway = Blocks.PC21.id,
                    SkywayEdge = Blocks.PC10.id,
                    Emissive = Blocks.ACL_ALICE.id
                };

                generationJob.Schedule(totalSectorCount, jobBatchSize).Complete();

                long voxelWrites = 0;
                int minTerrainHeight = int.MaxValue;
                int maxTerrainHeight = int.MinValue;
                for (int i = 0; i < sectorStats.Length; i++)
                {
                    SectorGenerationStats stats = sectorStats[i];
                    voxelWrites += stats.VoxelWrites;
                    if (stats.TerrainColumns > 0)
                    {
                        minTerrainHeight = math.min(minTerrainHeight, stats.MinTerrainHeight);
                        maxTerrainHeight = math.max(maxTerrainHeight, stats.MaxTerrainHeight);
                    }
                }

                int brickCount = 0;
                foreach (var pair in Sectors)
                {
                    brickCount += pair.Value.NonEmptyBrickCount;
                }

                stopwatch.Stop();
                report = new GenerationReport
                {
                    SectorCount = totalSectorCount,
                    SizeInBlocks = sectorCount * SectorSize,
                    VoxelWrites = voxelWrites,
                    BrickCount = brickCount,
                    HostMemoryKB = GetHostMemoryUsageKB(),
                    Seconds = stopwatch.Elapsed.TotalSeconds,
                    MinTerrainHeight = minTerrainHeight == int.MaxValue ? 0 : minTerrainHeight,
                    MaxTerrainHeight = maxTerrainHeight == int.MinValue ? 0 : maxTerrainHeight
                };
                generationComplete = true;
                RefreshHudText();

                Debug.Log(
                    $"HORIZON generated {report.SizeInBlocks.x:N0} x {report.SizeInBlocks.y:N0} x " +
                    $"{report.SizeInBlocks.z:N0} voxels across {report.SectorCount:N0} sectors in " +
                    $"{report.Seconds:F2}s. {report.VoxelWrites:N0} voxel writes, " +
                    $"{report.BrickCount:N0} allocated bricks, {FormatBytes(report.HostMemoryKB * 1024UL)} host storage.",
                    this);
            }
            catch
            {
                generationStarted = false;
                throw;
            }
            finally
            {
                if (sectorStats.IsCreated)
                {
                    sectorStats.Dispose();
                }

                if (sectorHandles.IsCreated)
                {
                    sectorHandles.Dispose();
                }

                if (sectorPositions.IsCreated)
                {
                    sectorPositions.Dispose();
                }
            }
        }

        [ContextMenu("Preset: Wide / 2K")]
        private void UseWidePreset()
        {
            ApplyPreset(new Vector3Int(16, 3, 16), TerrainFillMode.SurfaceShell, 40);
        }

        [ContextMenu("Preset: Stress / 4K")]
        private void UseStressPreset()
        {
            ApplyPreset(new Vector3Int(32, 4, 32), TerrainFillMode.SurfaceShell, 48);
        }

        [ContextMenu("Preset: Dense / 1K Solid")]
        private void UseDensePreset()
        {
            ApplyPreset(new Vector3Int(8, 3, 8), TerrainFillMode.SolidToWorldFloor, 128);
        }

        private void ApplyPreset(Vector3Int sectors, TerrainFillMode fillMode, int shellDepth)
        {
            if (Application.isPlaying && generationStarted)
            {
                Debug.LogWarning("World presets take effect the next time Play mode starts.", this);
            }

            sizeInSectors = sectors;
            terrainFill = fillMode;
            surfaceShellDepth = shellDepth;
        }

        private void RefreshHudText()
        {
            float fps = 1f / math.max(smoothedFrameTime, 0.0001f);
            hudText =
                "HORIZON // PROCEDURAL BENCHMARK\n" +
                $"{report.SizeInBlocks.x:N0} × {report.SizeInBlocks.y:N0} × {report.SizeInBlocks.z:N0} voxels" +
                $"  |  {report.SectorCount:N0} sectors\n" +
                $"{report.VoxelWrites:N0} voxel writes  |  {report.BrickCount:N0} bricks" +
                $"  |  {FormatBytes(report.HostMemoryKB * 1024UL)}\n" +
                $"Generated {report.Seconds:F2}s  |  terrain Y {report.MinTerrainHeight}–{report.MaxTerrainHeight}" +
                $"  |  {fps:F0} FPS";
        }

        private void OnGUI()
        {
            if (!showBenchmarkHud || !generationComplete || string.IsNullOrEmpty(hudText))
            {
                return;
            }

            if (hudStyle == null)
            {
                hudStyle = new GUIStyle(GUI.skin.box)
                {
                    alignment = TextAnchor.UpperLeft,
                    fontSize = 14,
                    padding = new RectOffset(12, 12, 10, 10),
                    richText = false
                };
            }

            const float width = 525f;
            GUI.Box(new Rect(Screen.width - width - 16f, 16f, width, 94f), hudText, hudStyle);
        }

        private static float2 SeedToOffset(int value)
        {
            uint a = Hash((uint)value ^ 0xA511E9B3u);
            uint b = Hash((uint)value ^ 0x63D83595u);
            return new float2(
                (a & 0xFFFFu) * (8192f / 65535f),
                (b & 0xFFFFu) * (8192f / 65535f));
        }

        private static uint Hash(uint value)
        {
            value ^= value >> 16;
            value *= 0x7FEB352Du;
            value ^= value >> 15;
            value *= 0x846CA68Bu;
            value ^= value >> 16;
            return value;
        }

        private static string FormatBytes(ulong bytes)
        {
            const double kib = 1024d;
            const double mib = kib * 1024d;
            const double gib = mib * 1024d;

            if (bytes >= gib)
            {
                return $"{bytes / gib:F2} GiB";
            }

            if (bytes >= mib)
            {
                return $"{bytes / mib:F1} MiB";
            }

            return $"{bytes / kib:F1} KiB";
        }

        [BurstCompile(FloatMode = FloatMode.Fast, FloatPrecision = FloatPrecision.Low)]
        private struct GenerateWorldJob : IJobParallelFor
        {
            [ReadOnly]
            public NativeArray<int3> SectorPositions;

            [ReadOnly]
            public NativeArray<SectorHandle> SectorHandles;

            [WriteOnly]
            public NativeArray<SectorGenerationStats> Stats;

            public int3 WorldMin;
            public int3 WorldMaxExclusive;
            public float2 WorldCenter;
            public float2 SeedOffset;
            public int Seed;
            public int SeaLevel;
            public float MountainRelief;
            public float FeatureScale;
            public float CrownRadius;
            public float EdgeFadeDistance;
            public int SurfaceShellDepth;
            public byte FillToWorldFloor;
            public byte GenerateWater;
            public byte GenerateForests;
            public byte GenerateCrown;
            public byte GenerateSkyway;

            public ushort Stone;
            public ushort Dirt;
            public ushort Meadow;
            public ushort ForestLeaf;
            public ushort ForestLeafLight;
            public ushort Trunk;
            public ushort Sand;
            public ushort Mesa;
            public ushort Snow;
            public ushort Water;
            public ushort CrystalDark;
            public ushort CrystalLight;
            public ushort Skyway;
            public ushort SkywayEdge;
            public ushort Emissive;

            private struct TerrainSample
            {
                public float Height;
                public float Ridge;
                public float Moisture;
                public float Aridity;
            }

            public void Execute(int index)
            {
                int3 sectorPosition = SectorPositions[index];
                SectorHandle sector = SectorHandles[index];
                int3 sectorOrigin = sectorPosition * SectorSize;
                int sectorMinY = sectorOrigin.y;
                int sectorMaxY = sectorMinY + SectorSize - 1;

                long voxelWrites = 0;
                int terrainColumns = 0;
                int minTerrainHeight = int.MaxValue;
                int maxTerrainHeight = int.MinValue;

                for (int z = 0; z < SectorSize; z++)
                {
                    int wz = sectorOrigin.z + z;
                    for (int x = 0; x < SectorSize; x++)
                    {
                        int wx = sectorOrigin.x + x;
                        float2 worldPosition = new float2(wx, wz);
                        TerrainSample terrain = SampleTerrain(worldPosition);
                        int terrainHeight = math.clamp(
                            (int)math.floor(terrain.Height),
                            WorldMin.y,
                            WorldMaxExclusive.y - 1);

                        terrainColumns++;
                        minTerrainHeight = math.min(minTerrainHeight, terrainHeight);
                        maxTerrainHeight = math.max(maxTerrainHeight, terrainHeight);

                        WriteTerrainColumn(
                            sector,
                            x,
                            z,
                            sectorMinY,
                            sectorMaxY,
                            terrainHeight,
                            terrain,
                            ref voxelWrites);

                        if (GenerateWater != 0)
                        {
                            WriteWaterColumn(
                                sector,
                                x,
                                z,
                                sectorMinY,
                                sectorMaxY,
                                terrainHeight,
                                ref voxelWrites);
                        }

                        if (GenerateForests != 0)
                        {
                            WriteTreeColumn(
                                sector,
                                x,
                                z,
                                sectorMinY,
                                sectorMaxY,
                                worldPosition,
                                terrain,
                                terrainHeight,
                                ref voxelWrites);
                        }

                        if (GenerateSkyway != 0)
                        {
                            WriteSkywayColumn(
                                sector,
                                x,
                                z,
                                sectorMinY,
                                sectorMaxY,
                                worldPosition,
                                terrainHeight,
                                ref voxelWrites);
                        }

                        if (GenerateCrown != 0)
                        {
                            WriteCrownColumn(
                                sector,
                                x,
                                z,
                                sectorMinY,
                                sectorMaxY,
                                worldPosition,
                                ref voxelWrites);
                        }
                    }
                }

                Stats[index] = new SectorGenerationStats
                {
                    VoxelWrites = voxelWrites,
                    TerrainColumns = terrainColumns,
                    MinTerrainHeight = minTerrainHeight,
                    MaxTerrainHeight = maxTerrainHeight
                };
            }

            private void WriteTerrainColumn(
                SectorHandle sector,
                int x,
                int z,
                int sectorMinY,
                int sectorMaxY,
                int terrainHeight,
                TerrainSample terrain,
                ref long voxelWrites)
            {
                int columnBottom = FillToWorldFloor != 0
                    ? WorldMin.y
                    : math.max(WorldMin.y, terrainHeight - SurfaceShellDepth + 1);
                int fromY = math.max(columnBottom, sectorMinY);
                int toY = math.min(terrainHeight, sectorMaxY);

                for (int wy = fromY; wy <= toY; wy++)
                {
                    int depth = terrainHeight - wy;
                    ushort block = ChooseTerrainBlock(terrainHeight, depth, terrain);
                    sector.SetBlock(x, wy - sectorMinY, z, new Block(block));
                    voxelWrites++;
                }
            }

            private ushort ChooseTerrainBlock(int terrainHeight, int depth, TerrainSample terrain)
            {
                bool beach = terrainHeight <= SeaLevel + 4;
                bool highSnow = terrainHeight >= SeaLevel + 104;
                bool arid = terrain.Aridity > 0.63f;

                if (depth == 0)
                {
                    if (beach)
                    {
                        return Sand;
                    }

                    if (highSnow)
                    {
                        return Snow;
                    }

                    if (arid)
                    {
                        return ((terrainHeight / 5) & 1) == 0 ? Mesa : Sand;
                    }

                    if (terrain.Ridge > 0.72f && terrainHeight > SeaLevel + 32)
                    {
                        return Stone;
                    }

                    return Meadow;
                }

                if (depth <= 3)
                {
                    return beach ? Sand : arid ? Mesa : Dirt;
                }

                if (arid && depth <= 14)
                {
                    return (((terrainHeight - depth) / 4) & 1) == 0 ? Mesa : Sand;
                }

                return Stone;
            }

            private void WriteWaterColumn(
                SectorHandle sector,
                int x,
                int z,
                int sectorMinY,
                int sectorMaxY,
                int terrainHeight,
                ref long voxelWrites)
            {
                if (terrainHeight >= SeaLevel)
                {
                    return;
                }

                int fromY = math.max(terrainHeight + 1, sectorMinY);
                int toY = math.min(SeaLevel, sectorMaxY);
                for (int wy = fromY; wy <= toY; wy++)
                {
                    sector.SetBlock(x, wy - sectorMinY, z, new Block(Water));
                    voxelWrites++;
                }
            }

            private void WriteTreeColumn(
                SectorHandle sector,
                int x,
                int z,
                int sectorMinY,
                int sectorMaxY,
                float2 worldPosition,
                TerrainSample terrain,
                int terrainHeight,
                ref long voxelWrites)
            {
                if (terrainHeight <= SeaLevel + 4 ||
                    terrainHeight >= SeaLevel + 91 ||
                    terrain.Moisture < 0.08f ||
                    terrain.Aridity > 0.62f)
                {
                    return;
                }

                float distanceFromCrown = math.length(worldPosition - WorldCenter);
                if (distanceFromCrown < CrownRadius * 1.2f)
                {
                    return;
                }

                float cellSize = math.max(18f, 24f * FeatureScale);
                int2 cell = (int2)math.floor((worldPosition - WorldCenter) / cellSize);
                uint treeHash = HashCell(cell, 0xB5297A4Du);
                float spawnChance = math.saturate(0.34f + terrain.Moisture * 0.34f);
                if (Hash01(treeHash) > spawnChance)
                {
                    return;
                }

                float2 jitter = new float2(
                    HashSigned(treeHash ^ 0x68E31DA4u),
                    HashSigned(treeHash ^ 0x1B56C4E9u)) * cellSize * 0.28f;
                float2 treeCenter = WorldCenter + ((float2)cell + 0.5f) * cellSize + jitter;
                float2 treeDelta = worldPosition - treeCenter;
                float horizontalDistance = math.length(treeDelta);
                if (horizontalDistance > 6.25f)
                {
                    return;
                }

                TerrainSample anchorTerrain = SampleTerrain(treeCenter);
                int baseY = math.clamp(
                    (int)math.floor(anchorTerrain.Height),
                    WorldMin.y,
                    WorldMaxExclusive.y - 1);
                if (baseY <= SeaLevel + 4 ||
                    baseY >= SeaLevel + 91 ||
                    anchorTerrain.Moisture < 0.08f ||
                    anchorTerrain.Aridity > 0.62f)
                {
                    return;
                }

                int treeHeight = 10 + (int)((treeHash >> 8) & 7u);
                if (horizontalDistance <= 1.05f)
                {
                    WriteVertical(
                        sector,
                        x,
                        z,
                        sectorMinY,
                        sectorMaxY,
                        baseY + 1,
                        baseY + treeHeight,
                        Trunk,
                        ref voxelWrites);
                }

                int canopyBottom = baseY + treeHeight - 4;
                int canopyTop = baseY + treeHeight + 5;
                int fromY = math.max(canopyBottom, sectorMinY);
                int toY = math.min(canopyTop, sectorMaxY);
                for (int wy = fromY; wy <= toY; wy++)
                {
                    float verticalDistance = math.abs(wy - (baseY + treeHeight + 1));
                    float canopyRadius = 6.1f - verticalDistance * 0.62f;
                    if (horizontalDistance <= canopyRadius)
                    {
                        ushort leaf = ((wxzHash((int)worldPosition.x, wy, (int)worldPosition.y) & 3u) == 0u)
                            ? ForestLeafLight
                            : ForestLeaf;
                        sector.SetBlock(x, wy - sectorMinY, z, new Block(leaf));
                        voxelWrites++;
                    }
                }
            }

            private void WriteSkywayColumn(
                SectorHandle sector,
                int x,
                int z,
                int sectorMinY,
                int sectorMaxY,
                float2 worldPosition,
                int terrainHeight,
                ref long voxelWrites)
            {
                float localX = worldPosition.x - WorldCenter.x;
                float pathZ = WorldCenter.y +
                              math.sin(localX / (205f * FeatureScale) + Seed * 0.000013f) *
                              (82f * FeatureScale) +
                              math.sin(localX / (71f * FeatureScale)) * (15f * FeatureScale);
                float crossDistance = math.abs(worldPosition.y - pathZ);
                if (crossDistance > 7.25f)
                {
                    return;
                }

                int deckY = SeaLevel + 78 +
                            (int)math.round(math.sin(localX / (310f * FeatureScale)) * 13f);
                deckY = math.clamp(deckY, WorldMin.y + 12, WorldMaxExclusive.y - 8);

                ushort deckBlock = crossDistance > 5.3f ? SkywayEdge : Skyway;
                WriteVertical(
                    sector,
                    x,
                    z,
                    sectorMinY,
                    sectorMaxY,
                    deckY - 2,
                    deckY,
                    deckBlock,
                    ref voxelWrites);

                if (crossDistance > 5.3f)
                {
                    WriteVertical(
                        sector,
                        x,
                        z,
                        sectorMinY,
                        sectorMaxY,
                        deckY + 1,
                        deckY + 3,
                        Emissive,
                        ref voxelWrites);
                }

                float supportSpacing = math.max(72f, 112f * FeatureScale);
                float supportDistance = DistanceToPeriod(localX, supportSpacing);
                if (supportDistance <= 1.4f && crossDistance <= 2.2f)
                {
                    WriteVertical(
                        sector,
                        x,
                        z,
                        sectorMinY,
                        sectorMaxY,
                        terrainHeight + 1,
                        deckY - 3,
                        CrystalDark,
                        ref voxelWrites);
                }

                if (DistanceToPeriod(localX, 36f * FeatureScale) <= 0.65f && crossDistance <= 5.3f)
                {
                    SetWorldY(
                        sector,
                        x,
                        z,
                        sectorMinY,
                        sectorMaxY,
                        deckY + 1,
                        Emissive,
                        ref voxelWrites);
                }
            }

            private void WriteCrownColumn(
                SectorHandle sector,
                int x,
                int z,
                int sectorMinY,
                int sectorMaxY,
                float2 worldPosition,
                ref long voxelWrites)
            {
                float2 fromCenter = worldPosition - WorldCenter;
                float angle = math.atan2(fromCenter.y, fromCenter.x);
                const int towerCount = 12;
                const float tau = math.PI * 2f;
                int rawTowerIndex = (int)math.round(angle * (towerCount / tau));
                int towerIndex = ((rawTowerIndex % towerCount) + towerCount) % towerCount;
                float towerAngle = towerIndex * (tau / towerCount);
                float2 towerCenter = WorldCenter + new float2(
                    math.cos(towerAngle),
                    math.sin(towerAngle)) * CrownRadius;
                float towerDistance = math.length(worldPosition - towerCenter);

                uint towerHash = Hash((uint)(towerIndex + Seed * 31));
                float towerRadius = 10f + (towerHash & 3u);
                if (towerDistance > towerRadius)
                {
                    return;
                }

                TerrainSample anchorTerrain = SampleTerrain(towerCenter);
                int baseY = math.max(SeaLevel + 3, (int)math.floor(anchorTerrain.Height));
                int towerHeight = 112 + (int)((towerHash >> 4) & 31u);
                int maxTowerY = math.min(baseY + towerHeight, WorldMaxExclusive.y - 4);
                int fromY = math.max(baseY + 1, sectorMinY);
                int toY = math.min(maxTowerY, sectorMaxY);

                for (int wy = fromY; wy <= toY; wy++)
                {
                    float height01 = (wy - baseY) / (float)math.max(1, towerHeight);
                    float allowedRadius = towerRadius * (1f - 0.3f * height01 * height01 * height01);
                    bool outerShell = towerDistance >= allowedRadius - 1.75f;
                    bool glowingCore = towerDistance <= 1.15f;
                    bool ringFloor = ((wy - baseY) % 18) <= 1;

                    if (towerDistance <= allowedRadius && (outerShell || glowingCore || ringFloor))
                    {
                        ushort block = glowingCore
                            ? Emissive
                            : ringFloor
                                ? CrystalLight
                                : CrystalDark;
                        sector.SetBlock(x, wy - sectorMinY, z, new Block(block));
                        voxelWrites++;
                    }
                }

                int beaconY = maxTowerY + 1;
                if (towerDistance <= 2.25f)
                {
                    SetWorldY(
                        sector,
                        x,
                        z,
                        sectorMinY,
                        sectorMaxY,
                        beaconY,
                        Emissive,
                        ref voxelWrites);
                    SetWorldY(
                        sector,
                        x,
                        z,
                        sectorMinY,
                        sectorMaxY,
                        beaconY + 1,
                        Emissive,
                        ref voxelWrites);
                }
            }

            private TerrainSample SampleTerrain(float2 worldPosition)
            {
                float safeFeatureScale = math.max(0.35f, FeatureScale);
                float2 q = worldPosition + SeedOffset;
                float2 warp = new float2(
                    noise.snoise(q / (760f * safeFeatureScale) + new float2(19.17f, -7.31f)),
                    noise.snoise(q / (690f * safeFeatureScale) + new float2(-13.43f, 23.71f)));
                float2 warped = q + warp * (112f * safeFeatureScale);

                float continent = noise.snoise(warped / (1180f * safeFeatureScale));
                float rolling = noise.snoise(warped / (430f * safeFeatureScale));
                float ridgeRaw = 1f - math.abs(noise.snoise(
                    warped / (285f * safeFeatureScale) + new float2(4.27f, 9.13f)));
                float ridge = math.pow(math.saturate((ridgeRaw - 0.28f) / 0.72f), 2.15f);
                float mountainMask = math.saturate(0.52f + continent * 0.58f + rolling * 0.22f);
                float detail = noise.snoise(warped / (82f * safeFeatureScale));

                float moisture = noise.snoise(
                    q / (710f * safeFeatureScale) + new float2(-31.7f, 14.2f)) * 0.5f + 0.5f;
                float aridity = noise.snoise(
                    q / (940f * safeFeatureScale) + new float2(11.8f, 37.4f)) * 0.5f + 0.5f;

                float height =
                    SeaLevel + 24f +
                    continent * 34f +
                    rolling * 19f +
                    ridge * MountainRelief * mountainMask +
                    detail * 7f;

                // Broad terracing makes dry biomes read as monumental mesas from long distances.
                float terraceBlend = math.saturate((aridity - 0.58f) * 3.2f);
                float terracedHeight = math.round(height / 6f) * 6f;
                height = math.lerp(height, terracedHeight, terraceBlend * 0.72f);

                // A continuous river crosses the full map. Its wide shoulders create an open valley,
                // while the bed sits below sea level so the ocean material naturally fills it.
                float localX = worldPosition.x - WorldCenter.x;
                float riverCenterZ =
                    WorldCenter.y +
                    math.sin(localX / (330f * safeFeatureScale) + Seed * 0.000017f) *
                    (118f * safeFeatureScale) +
                    noise.snoise(new float2(
                        localX / (760f * safeFeatureScale),
                        SeedOffset.y * 0.0017f)) * (68f * safeFeatureScale);
                float riverDistance = math.abs(worldPosition.y - riverCenterZ);
                float riverMask = 1f - math.smoothstep(
                    17f * safeFeatureScale,
                    105f * safeFeatureScale,
                    riverDistance);
                float riverBed = SeaLevel - 11f +
                                 noise.snoise(q / (117f * safeFeatureScale)) * 2.5f;
                height = math.lerp(height, math.min(height, riverBed), riverMask * 0.94f);

                // The centre is an enormous open lake and amphitheatre, not an enclosed cave.
                float radialDistance = math.length(worldPosition - WorldCenter);
                float basinMask = 1f - math.smoothstep(
                    CrownRadius * 0.43f,
                    CrownRadius * 0.76f,
                    radialDistance);
                height = math.lerp(height, math.min(height, SeaLevel - 9f), basinMask * 0.88f);
                float crownRidge = 1f - math.smoothstep(
                    CrownRadius * 0.12f,
                    CrownRadius * 0.34f,
                    math.abs(radialDistance - CrownRadius));
                height += crownRidge * 43f;

                // Sink the outer coastline below sea level so a finite benchmark has a deliberate
                // island silhouette instead of vertical walls at its allocation boundary.
                float edgeDistance = math.min(
                    math.min(worldPosition.x - WorldMin.x, WorldMaxExclusive.x - 1f - worldPosition.x),
                    math.min(worldPosition.y - WorldMin.z, WorldMaxExclusive.z - 1f - worldPosition.y));
                float edgeMask = math.smoothstep(0f, EdgeFadeDistance, edgeDistance);
                height = math.lerp(SeaLevel - 18f, height, edgeMask);
                height = math.clamp(height, WorldMin.y + 2f, WorldMaxExclusive.y - 20f);

                return new TerrainSample
                {
                    Height = height,
                    Ridge = ridge,
                    Moisture = moisture,
                    Aridity = aridity
                };
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static void WriteVertical(
                SectorHandle sector,
                int x,
                int z,
                int sectorMinY,
                int sectorMaxY,
                int fromWorldY,
                int toWorldY,
                ushort block,
                ref long voxelWrites)
            {
                int fromY = math.max(fromWorldY, sectorMinY);
                int toY = math.min(toWorldY, sectorMaxY);
                for (int wy = fromY; wy <= toY; wy++)
                {
                    sector.SetBlock(x, wy - sectorMinY, z, new Block(block));
                    voxelWrites++;
                }
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static void SetWorldY(
                SectorHandle sector,
                int x,
                int z,
                int sectorMinY,
                int sectorMaxY,
                int worldY,
                ushort block,
                ref long voxelWrites)
            {
                if (worldY < sectorMinY || worldY > sectorMaxY)
                {
                    return;
                }

                sector.SetBlock(x, worldY - sectorMinY, z, new Block(block));
                voxelWrites++;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static float DistanceToPeriod(float value, float period)
            {
                float wrapped = value - math.round(value / period) * period;
                return math.abs(wrapped);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private uint HashCell(int2 cell, uint salt)
            {
                uint value = (uint)cell.x * 0x9E3779B9u;
                value ^= (uint)cell.y * 0x85EBCA6Bu;
                value ^= (uint)Seed;
                value ^= salt;
                return Hash(value);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private uint wxzHash(int x, int y, int z)
            {
                uint value = (uint)x * 0x8DA6B343u;
                value ^= (uint)y * 0xD8163841u;
                value ^= (uint)z * 0xCB1AB31Fu;
                value ^= (uint)Seed;
                return Hash(value);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static float Hash01(uint value)
            {
                return (Hash(value) & 0x00FFFFFFu) * (1f / 16777215f);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static float HashSigned(uint value)
            {
                return Hash01(value) * 2f - 1f;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static uint Hash(uint value)
            {
                value ^= value >> 16;
                value *= 0x7FEB352Du;
                value ^= value >> 15;
                value *= 0x846CA68Bu;
                value ^= value >> 16;
                return value;
            }
        }
    }
}
