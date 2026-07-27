using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Serialization;
using Voxelis;

namespace Titania
{
    /// <summary>
    /// A deterministic large-world benchmark built from two fields:
    /// a domain-warped rock density and a tapered, porous gyroid monument.
    ///
    /// X/Z are centred around the entity. Y starts at local zero. Empty sky sectors outside the
    /// monument are not allocated, so a 1K or 2K vertical range does not multiply terrain storage.
    /// </summary>
    [AddComponentMenu("Titania/Worlds/Horizon Showcase World")]
    [DisallowMultipleComponent]
    public sealed class HorizonShowcaseWorld : VoxelEntity
    {
        public enum TerrainFillMode
        {
            SurfaceShell,
            SolidToWorldFloor
        }

        private const int SectorSize = Sector.SECTOR_SIZE_IN_BLOCKS;

        [Header("World Volume")]
        [Tooltip("Dimensions in 128-voxel sectors. 32 x 8 x 32 is 4K x 1K x 4K.")]
        public Vector3Int sizeInSectors = new Vector3Int(32, 8, 32);

        [Tooltip("The complete density field is deterministic for a given seed.")]
        public int seed = 0x54495441;

        public bool generateOnStart = true;

        [Header("3D Rock Field")]
        [Min(1)]
        public int seaLevel = 128;

        [FormerlySerializedAs("mountainRelief")]
        [Tooltip("Vertical range of the large ridges. Detail is added above and below this silhouette.")]
        [Min(8f)]
        public float terrainRelief = 190f;

        [FormerlySerializedAs("featureScale")]
        [Tooltip("Horizontal feature scale. Larger values make every formation broader.")]
        [Range(0.4f, 3f)]
        public float worldScale = 1f;

        [Tooltip("Frequency and strength of fine ridges, cracks, and the near-surface 3D density.")]
        [Range(0f, 2f)]
        public float terrainDetail = 1.15f;

        [Tooltip("Strength of the 3D field around the nominal surface. Higher values produce more arches and overhangs.")]
        [Range(0f, 64f)]
        public float overhangStrength = 40f;

        [Tooltip("Subtracts sparse 3D Voronoi pockets from the rock field, chipping cliffs into ledges and cavities.")]
        [Range(0f, 1f)]
        public float voronoiFractureStrength = 0.72f;

        public TerrainFillMode terrainFill = TerrainFillMode.SurfaceShell;

        [Tooltip("Stored depth below the nominal surface in Surface Shell mode.")]
        [Range(16, 192)]
        public int surfaceShellDepth = 64;

        [FormerlySerializedAs("generateOceanAndRiver")]
        public bool generateWater = true;

        [Header("Gyroid Monument")]
        [FormerlySerializedAs("generateCrystalCrown")]
        public bool generateGyroidMonument = true;

        [Tooltip("Fraction of the usable vertical range occupied by the monument.")]
        [Range(0.35f, 0.96f)]
        public float monumentHeightFraction = 0.86f;

        [Tooltip("Maximum base radius. Small or short worlds reduce it automatically.")]
        [Range(64f, 768f)]
        public float monumentRadius = 420f;

        [Tooltip("World-space period of the domain-warped gyroid cells.")]
        [Range(10f, 80f)]
        public float monumentCellScale = 30f;

        [Tooltip("Thickness of the mathematical gyroid isosurface.")]
        [Range(0.06f, 0.42f)]
        public float monumentThickness = 0.19f;

        [Tooltip("Adds fine gyroid octaves, warped silhouette detail, and Voronoi chips to the monument.")]
        [Range(0f, 2f)]
        public float monumentFractalDetail = 1.2f;

        [Header("Benchmark")]
        [Tooltip("Initial brick capacity for terrain sectors. Sky-only monument sectors reserve much less.")]
        [Range(1, 256)]
        public int initialBrickCapacity = 64;

        [Range(1, 16)]
        public int jobBatchSize = 1;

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
            public int AllocatedSectorCount;
            public long VirtualSectorCount;
            public int3 SizeInBlocks;
            public long VoxelWrites;
            public int BrickCount;
            public ulong HostMemoryKB;
            public double Seconds;
            public int MinTerrainHeight;
            public int MaxTerrainHeight;
            public int MonumentBase;
            public int MonumentTop;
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
            terrainRelief = Mathf.Max(8f, terrainRelief);
            worldScale = Mathf.Clamp(worldScale, 0.4f, 3f);
            terrainDetail = Mathf.Clamp(terrainDetail, 0f, 2f);
            overhangStrength = Mathf.Clamp(overhangStrength, 0f, 64f);
            surfaceShellDepth = Mathf.Clamp(surfaceShellDepth, 16, 192);
            monumentHeightFraction = Mathf.Clamp(monumentHeightFraction, 0.35f, 0.96f);
            monumentRadius = Mathf.Clamp(monumentRadius, 64f, 768f);
            monumentCellScale = Mathf.Clamp(monumentCellScale, 10f, 80f);
            monumentThickness = Mathf.Clamp(monumentThickness, 0.06f, 0.42f);
            initialBrickCapacity = Mathf.Clamp(initialBrickCapacity, 1, 256);
            jobBatchSize = Mathf.Clamp(jobBatchSize, 1, 16);
        }

        [ContextMenu("Generate Horizon World")]
        public void Generate()
        {
            if (!Application.isPlaying)
            {
                Debug.LogWarning(
                    $"{nameof(HorizonShowcaseWorld)} allocates native voxel storage in Play mode. " +
                    "Enter Play mode or leave Generate On Start enabled.",
                    this);
                return;
            }

            if (generationStarted || Sectors.Count > 0)
            {
                Debug.LogWarning("Restart Play mode before regenerating this world.", this);
                return;
            }

            OnValidate();
            generationStarted = true;

            int3 sectorCount = new int3(sizeInSectors.x, sizeInSectors.y, sizeInSectors.z);
            int3 firstSector = new int3(-(sectorCount.x / 2), 0, -(sectorCount.z / 2));
            int3 worldMin = firstSector * SectorSize;
            int3 worldMaxExclusive = (firstSector + sectorCount) * SectorSize;
            float2 worldCenter = new float2(
                (worldMin.x + worldMaxExclusive.x) * 0.5f,
                (worldMin.z + worldMaxExclusive.z) * 0.5f);

            int worldCeiling = worldMaxExclusive.y;
            int clampedSeaLevel = math.clamp(seaLevel, worldMin.y + 2, worldCeiling - 4);
            float minHorizontalSpan = math.min(
                worldMaxExclusive.x - worldMin.x,
                worldMaxExclusive.z - worldMin.z);

            int monumentBase = math.clamp(clampedSeaLevel + 28, worldMin.y + 8, worldCeiling - 48);
            int usableMonumentHeight = math.max(32, worldCeiling - monumentBase - 24);
            int monumentHeight = math.max(
                32,
                (int)math.floor(usableMonumentHeight * monumentHeightFraction));
            int monumentTop = math.min(worldCeiling - 16, monumentBase + monumentHeight);
            monumentHeight = monumentTop - monumentBase;
            float effectiveMonumentRadius = math.min(
                monumentRadius,
                math.min(minHorizontalSpan * 0.22f, monumentHeight * 0.56f));
            float monumentOuterRadius =
                effectiveMonumentRadius *
                (1.25f + math.clamp(monumentFractalDetail, 0f, 2f) * 0.055f) +
                SectorSize;

            int terrainContentTop = math.min(
                worldCeiling,
                (int)math.ceil(
                    clampedSeaLevel +
                    84f +
                    terrainRelief * 1.32f +
                    overhangStrength * 1.6f));
            int terrainSectorLayers = math.clamp(
                (terrainContentTop - worldMin.y + SectorSize - 1) / SectorSize,
                1,
                sectorCount.y);

            List<int3> positions = BuildSparseSectorList(
                firstSector,
                sectorCount,
                worldCenter,
                terrainSectorLayers,
                monumentBase,
                monumentTop,
                monumentOuterRadius,
                generateGyroidMonument);

            NativeArray<int3> sectorPositions = default;
            NativeArray<SectorHandle> sectorHandles = default;
            NativeArray<SectorGenerationStats> sectorStats = default;
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();

            try
            {
                int allocatedSectorCount = positions.Count;
                sectorPositions = new NativeArray<int3>(
                    allocatedSectorCount,
                    Allocator.TempJob,
                    NativeArrayOptions.UninitializedMemory);
                sectorHandles = new NativeArray<SectorHandle>(
                    allocatedSectorCount,
                    Allocator.TempJob,
                    NativeArrayOptions.UninitializedMemory);
                sectorStats = new NativeArray<SectorGenerationStats>(
                    allocatedSectorCount,
                    Allocator.TempJob,
                    NativeArrayOptions.UninitializedMemory);

                for (int i = 0; i < allocatedSectorCount; i++)
                {
                    int3 sectorPosition = positions[i];
                    bool terrainLayer = sectorPosition.y - firstSector.y < terrainSectorLayers;
                    int capacity = terrainLayer
                        ? initialBrickCapacity
                        : math.min(initialBrickCapacity, 16);
                    SectorHandle sector = SectorHandle.AllocEmpty(capacity);
                    AddSectorAt(sectorPosition, sector);
                    sectorPositions[i] = sectorPosition;
                    sectorHandles[i] = sector;
                }

                float2 seedOffset2 = SeedToOffset(seed);
                var generationJob = new GenerateWorldJob
                {
                    SectorPositions = sectorPositions,
                    SectorHandles = sectorHandles,
                    Stats = sectorStats,
                    WorldMin = worldMin,
                    WorldMaxExclusive = worldMaxExclusive,
                    WorldCenter = worldCenter,
                    SeedOffset = new float3(seedOffset2.x, seedOffset2.y * 0.37f, seedOffset2.y),
                    Seed = seed,
                    SeaLevel = clampedSeaLevel,
                    TerrainContentTop = terrainContentTop,
                    TerrainRelief = terrainRelief,
                    WorldScale = worldScale,
                    TerrainDetail = terrainDetail,
                    OverhangStrength = overhangStrength,
                    VoronoiFractureStrength = voronoiFractureStrength,
                    SurfaceShellDepth = surfaceShellDepth,
                    FillToWorldFloor = terrainFill == TerrainFillMode.SolidToWorldFloor ? (byte)1 : (byte)0,
                    GenerateWater = generateWater ? (byte)1 : (byte)0,
                    GenerateMonument = generateGyroidMonument ? (byte)1 : (byte)0,
                    MonumentBase = monumentBase,
                    MonumentTop = monumentTop,
                    MonumentRadius = effectiveMonumentRadius,
                    MonumentCellScale = monumentCellScale,
                    MonumentThickness = monumentThickness,
                    MonumentFractalDetail = monumentFractalDetail,
                    EdgeFadeDistance = math.clamp(minHorizontalSpan * 0.105f, 96f, 460f),

                    Stone = Blocks.STONE.id,
                    DeepRock = Blocks.PC25.id,
                    SurfaceRock = Blocks.PC19.id,
                    Sand = Blocks.PC5.id,
                    Frost = Blocks.PC6.id,
                    Water = Blocks.M_2X.id,
                    MonumentDark = Blocks.PC25.id,
                    MonumentLight = Blocks.PC18.id,
                    MonumentFrame = Blocks.PC21.id,
                    Emissive = Blocks.ACL_ALICE.id
                };

                generationJob.Schedule(allocatedSectorCount, jobBatchSize).Complete();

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
                    AllocatedSectorCount = allocatedSectorCount,
                    VirtualSectorCount = (long)sectorCount.x * sectorCount.y * sectorCount.z,
                    SizeInBlocks = sectorCount * SectorSize,
                    VoxelWrites = voxelWrites,
                    BrickCount = brickCount,
                    HostMemoryKB = GetHostMemoryUsageKB(),
                    Seconds = stopwatch.Elapsed.TotalSeconds,
                    MinTerrainHeight = minTerrainHeight == int.MaxValue ? 0 : minTerrainHeight,
                    MaxTerrainHeight = maxTerrainHeight == int.MinValue ? 0 : maxTerrainHeight,
                    MonumentBase = monumentBase,
                    MonumentTop = monumentTop
                };
                generationComplete = true;
                RefreshHudText();

                Debug.Log(
                    $"HORIZON generated a {report.SizeInBlocks.x:N0} x {report.SizeInBlocks.y:N0} x " +
                    $"{report.SizeInBlocks.z:N0} volume in {report.Seconds:F2}s. " +
                    $"{report.AllocatedSectorCount:N0}/{report.VirtualSectorCount:N0} sectors allocated, " +
                    $"{report.VoxelWrites:N0} voxel writes, {report.BrickCount:N0} bricks, " +
                    $"{FormatBytes(report.HostMemoryKB * 1024UL)} host storage.",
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

        private static List<int3> BuildSparseSectorList(
            int3 firstSector,
            int3 sectorCount,
            float2 worldCenter,
            int terrainSectorLayers,
            int monumentBase,
            int monumentTop,
            float monumentOuterRadius,
            bool includeMonument)
        {
            int estimated = sectorCount.x * sectorCount.z * terrainSectorLayers;
            var result = new List<int3>(math.max(estimated, 1));
            float radiusSquared = monumentOuterRadius * monumentOuterRadius;

            for (int sy = 0; sy < sectorCount.y; sy++)
            {
                int sectorMinY = (firstSector.y + sy) * SectorSize;
                int sectorMaxY = sectorMinY + SectorSize - 1;
                bool terrainLayer = sy < terrainSectorLayers;
                bool monumentY = includeMonument &&
                                 sectorMaxY >= monumentBase &&
                                 sectorMinY <= monumentTop;

                for (int sz = 0; sz < sectorCount.z; sz++)
                {
                    int sectorMinZ = (firstSector.z + sz) * SectorSize;
                    int sectorMaxZ = sectorMinZ + SectorSize - 1;
                    for (int sx = 0; sx < sectorCount.x; sx++)
                    {
                        if (!terrainLayer && !monumentY)
                        {
                            continue;
                        }

                        int sectorMinX = (firstSector.x + sx) * SectorSize;
                        int sectorMaxX = sectorMinX + SectorSize - 1;
                        bool monumentXZ = monumentY &&
                                          SquaredDistanceToAabb(
                                              worldCenter,
                                              sectorMinX,
                                              sectorMaxX,
                                              sectorMinZ,
                                              sectorMaxZ) <= radiusSquared;

                        if (terrainLayer || monumentXZ)
                        {
                            result.Add(firstSector + new int3(sx, sy, sz));
                        }
                    }
                }
            }

            return result;
        }

        private static float SquaredDistanceToAabb(
            float2 point,
            float minX,
            float maxX,
            float minZ,
            float maxZ)
        {
            float dx = math.max(math.max(minX - point.x, 0f), point.x - maxX);
            float dz = math.max(math.max(minZ - point.y, 0f), point.y - maxZ);
            return dx * dx + dz * dz;
        }

        [ContextMenu("Preset: 4K x 1K Monument")]
        private void Use4K1KPreset()
        {
            ApplyPreset(new Vector3Int(32, 8, 32), 128, 190f, 64, 420f, 0.86f);
        }

        [ContextMenu("Preset: 4K x 2K Monument")]
        private void Use4K2KPreset()
        {
            ApplyPreset(new Vector3Int(32, 16, 32), 160, 220f, 72, 520f, 0.9f);
        }

        [ContextMenu("Preset: 2K Preview")]
        private void Use2KPreviewPreset()
        {
            ApplyPreset(new Vector3Int(16, 6, 16), 96, 150f, 56, 300f, 0.8f);
        }

        private void ApplyPreset(
            Vector3Int sectors,
            int newSeaLevel,
            float newRelief,
            int shellDepth,
            float newMonumentRadius,
            float heightFraction)
        {
            if (Application.isPlaying && generationStarted)
            {
                Debug.LogWarning("World presets take effect the next time Play mode starts.", this);
            }

            sizeInSectors = sectors;
            seaLevel = newSeaLevel;
            terrainRelief = newRelief;
            terrainDetail = 1.3f;
            overhangStrength = 40f;
            voronoiFractureStrength = 0.72f;
            surfaceShellDepth = shellDepth;
            monumentRadius = newMonumentRadius;
            monumentHeightFraction = heightFraction;
            monumentFractalDetail = 1.2f;
            terrainFill = TerrainFillMode.SurfaceShell;
            initialBrickCapacity = 64;
        }

        [ContextMenu("Place Sea Level At World Y = 0")]
        private void PlaceSeaLevelAtWorldZero()
        {
            Vector3 position = transform.position;
            position.y = -seaLevel;
            transform.position = position;
        }

        private void RefreshHudText()
        {
            float fps = 1f / math.max(smoothedFrameTime, 0.0001f);
            hudText =
                "HORIZON // 3D DENSITY BENCHMARK\n" +
                $"{report.SizeInBlocks.x:N0} × {report.SizeInBlocks.y:N0} × {report.SizeInBlocks.z:N0} voxels" +
                $"  |  {report.AllocatedSectorCount:N0}/{report.VirtualSectorCount:N0} sectors\n" +
                $"{report.VoxelWrites:N0} writes  |  {report.BrickCount:N0} bricks" +
                $"  |  {FormatBytes(report.HostMemoryKB * 1024UL)}\n" +
                $"Generated {report.Seconds:F2}s  |  terrain Y {report.MinTerrainHeight}–{report.MaxTerrainHeight}" +
                $"  |  monument Y {report.MonumentBase}–{report.MonumentTop}  |  {fps:F0} FPS";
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
                    padding = new RectOffset(12, 12, 10, 10)
                };
            }

            const float width = 650f;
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
            public float3 SeedOffset;
            public int Seed;
            public int SeaLevel;
            public int TerrainContentTop;
            public float TerrainRelief;
            public float WorldScale;
            public float TerrainDetail;
            public float OverhangStrength;
            public float VoronoiFractureStrength;
            public int SurfaceShellDepth;
            public byte FillToWorldFloor;
            public byte GenerateWater;
            public byte GenerateMonument;
            public int MonumentBase;
            public int MonumentTop;
            public float MonumentRadius;
            public float MonumentCellScale;
            public float MonumentThickness;
            public float MonumentFractalDetail;
            public float EdgeFadeDistance;

            public ushort Stone;
            public ushort DeepRock;
            public ushort SurfaceRock;
            public ushort Sand;
            public ushort Frost;
            public ushort Water;
            public ushort MonumentDark;
            public ushort MonumentLight;
            public ushort MonumentFrame;
            public ushort Emissive;

            private struct TerrainSample
            {
                public float Height;
                public float Ridge;
                public float Fine;
            }

            private struct RockSample
            {
                public float Density;
                public float Geology;
            }

            public void Execute(int index)
            {
                int3 sectorPosition = SectorPositions[index];
                SectorHandle sector = SectorHandles[index];
                int3 sectorOrigin = sectorPosition * SectorSize;
                int sectorMinY = sectorOrigin.y;
                int sectorMaxY = sectorMinY + SectorSize - 1;
                bool terrainLayer = sectorMinY < TerrainContentTop;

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

                        if (terrainLayer)
                        {
                            TerrainSample terrain = SampleTerrain(worldPosition);
                            int nominalHeight = math.clamp(
                                (int)math.floor(terrain.Height),
                                WorldMin.y,
                                WorldMaxExclusive.y - 1);

                            terrainColumns++;
                            minTerrainHeight = math.min(minTerrainHeight, nominalHeight);
                            maxTerrainHeight = math.max(maxTerrainHeight, nominalHeight);

                            if (GenerateWater != 0)
                            {
                                WriteWaterColumn(
                                    sector,
                                    x,
                                    z,
                                    sectorMinY,
                                    sectorMaxY,
                                    nominalHeight,
                                    ref voxelWrites);
                            }

                            WriteTerrainColumn(
                                sector,
                                x,
                                z,
                                sectorMinY,
                                sectorMaxY,
                                worldPosition,
                                nominalHeight,
                                terrain,
                                ref voxelWrites);
                        }

                        if (GenerateMonument != 0)
                        {
                            WriteMonumentColumn(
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

            private void WriteWaterColumn(
                SectorHandle sector,
                int x,
                int z,
                int sectorMinY,
                int sectorMaxY,
                int nominalHeight,
                ref long voxelWrites)
            {
                if (nominalHeight >= SeaLevel)
                {
                    return;
                }

                int fromY = math.max(nominalHeight + 1, sectorMinY);
                int toY = math.min(SeaLevel, sectorMaxY);
                for (int wy = fromY; wy <= toY; wy++)
                {
                    sector.SetBlock(x, wy - sectorMinY, z, new Block(Water));
                    voxelWrites++;
                }
            }

            private void WriteTerrainColumn(
                SectorHandle sector,
                int x,
                int z,
                int sectorMinY,
                int sectorMaxY,
                float2 worldPosition,
                int nominalHeight,
                TerrainSample terrain,
                ref long voxelWrites)
            {
                int densityBandBelow =
                    32 +
                    (int)math.round(TerrainDetail * 12f) +
                    (int)math.round(VoronoiFractureStrength * 8f);
                int overhangHeight = 16 + (int)math.ceil(OverhangStrength * 1.55f);
                int columnBottom = FillToWorldFloor != 0
                    ? WorldMin.y
                    : math.max(WorldMin.y, nominalHeight - SurfaceShellDepth + 1);
                int columnTop = math.min(
                    WorldMaxExclusive.y - 1,
                    nominalHeight + overhangHeight);
                int fromY = math.max(columnBottom, sectorMinY);
                int toY = math.min(columnTop, sectorMaxY);

                for (int wy = fromY; wy <= toY; wy++)
                {
                    float density;
                    RockSample rock = default;
                    bool sampledDensity = false;
                    if (wy <= nominalHeight - densityBandBelow || TerrainDetail <= 0.001f)
                    {
                        density = nominalHeight - wy + 1f;
                    }
                    else
                    {
                        float3 position = new float3(worldPosition.x, wy, worldPosition.y);
                        rock = SampleRockDensity(position);
                        sampledDensity = true;
                        density = nominalHeight - wy + rock.Density * OverhangStrength;
                    }

                    if (density <= 0f)
                    {
                        continue;
                    }

                    ushort block = ChooseTerrainBlock(
                        wy,
                        density,
                        terrain,
                        sampledDensity ? rock.Geology : 0f);
                    sector.SetBlock(x, wy - sectorMinY, z, new Block(block));
                    voxelWrites++;
                }
            }

            private ushort ChooseTerrainBlock(
                int worldY,
                float density,
                TerrainSample terrain,
                float geology)
            {
                float rockSkinDepth = 7f + OverhangStrength * 0.16f;
                bool rockSkin = density <= rockSkinDepth;
                if (rockSkin && worldY <= SeaLevel + 4)
                {
                    return Sand;
                }

                // Frost is reserved for genuinely high, broad patches instead of a thin
                // altitude contour. The previous low one-voxel skin produced severe moiré.
                float frostLine = SeaLevel + TerrainRelief * 1.04f;
                if (rockSkin && worldY >= frostLine && geology > -0.18f)
                {
                    return Frost;
                }

                if (!rockSkin)
                {
                    return Stone;
                }

                // Broad coherent patches read as geology. They deliberately do not follow
                // the density contour, so steep voxel faces do not become alternating bands.
                if (geology < -0.48f)
                {
                    return DeepRock;
                }

                return geology > 0.5f && terrain.Ridge < 0.86f
                    ? SurfaceRock
                    : Stone;
            }

            private TerrainSample SampleTerrain(float2 worldPosition)
            {
                float scale = math.max(0.4f, WorldScale);
                float detail = math.max(0.05f, TerrainDetail);
                float2 q = worldPosition + SeedOffset.xz;

                float2 warp = new float2(
                    noise.snoise(q / (820f * scale) + new float2(17.2f, -9.4f)),
                    noise.snoise(q / (710f * scale) + new float2(-21.7f, 14.8f)));
                float2 warped = q + warp * (165f * scale);

                float macro = noise.snoise(warped / (910f * scale));
                float ridgeLarge = 1f - math.abs(noise.snoise(
                    warped / (335f * scale) + new float2(5.3f, 12.7f)));
                ridgeLarge = math.pow(math.saturate(ridgeLarge), 2.35f);

                float ridgeFine = 1f - math.abs(noise.snoise(
                    warped / (118f * scale / detail) + new float2(-8.1f, 3.7f)));
                ridgeFine = math.pow(math.saturate(ridgeFine), 3.1f);

                float fineA = noise.snoise(warped / (54f * scale / detail));
                float fineB = noise.snoise(
                    warped / (23f * scale / detail) + new float2(31.4f, -18.6f));
                float ridgeMicro = 1f - math.abs(fineB);
                ridgeMicro = math.pow(math.saturate(ridgeMicro), 3.4f);
                float micro = noise.snoise(
                    warped / (11.5f * scale / detail) + new float2(-43.1f, 27.9f));

                float2 cellular = noise.cellular(warped / (96f * scale / detail));
                float cellEdge = math.saturate(
                    1f - (cellular.y - cellular.x) * 7.5f);
                float cellPocket = math.saturate((0.43f - cellular.x) * 3.8f);
                cellPocket *= cellPocket * (3f - 2f * cellPocket);

                float height =
                    SeaLevel + 48f +
                    macro * TerrainRelief * 0.28f +
                    ridgeLarge * TerrainRelief * 0.68f +
                    (ridgeFine - 0.32f) * TerrainRelief * 0.24f +
                    fineA * (11f * detail) +
                    fineB * (4.5f * detail) -
                    (ridgeMicro - 0.28f) * (7f * detail) +
                    micro * (2.2f * detail) -
                    cellEdge * (10f * detail) -
                    cellPocket * (7f * detail * VoronoiFractureStrength);

                // Preserve a broad viewing court around the vertical monument while retaining detail.
                float radialDistance = math.length(worldPosition - WorldCenter);
                float clearing = 1f - math.smoothstep(
                    MonumentRadius * 0.72f,
                    MonumentRadius * 1.42f,
                    radialDistance);
                float courtHeight = SeaLevel + 22f + fineA * (7f * detail);
                height = math.lerp(height, courtHeight, clearing * 0.72f);

                // A finite world ends as an archipelago instead of a vertical allocation wall.
                float edgeDistance = math.min(
                    math.min(worldPosition.x - WorldMin.x, WorldMaxExclusive.x - 1f - worldPosition.x),
                    math.min(worldPosition.y - WorldMin.z, WorldMaxExclusive.z - 1f - worldPosition.y));
                float edgeMask = math.smoothstep(0f, EdgeFadeDistance, edgeDistance);
                height = math.lerp(SeaLevel - 18f, height, edgeMask);
                height = math.clamp(height, WorldMin.y + 2f, TerrainContentTop - 4f);

                return new TerrainSample
                {
                    Height = height,
                    Ridge = ridgeLarge,
                    Fine = fineA
                };
            }

            private RockSample SampleRockDensity(float3 worldPosition)
            {
                float scale = math.max(0.4f, WorldScale);
                float detail = math.max(0.12f, TerrainDetail);
                float3 q = worldPosition + SeedOffset;

                float warp = noise.snoise(q / (245f * scale));
                float3 warped = q + new float3(
                    warp,
                    math.sin(warp * 2.71f),
                    math.cos(warp * 2.19f)) * (31f * detail);

                float coarse = noise.snoise(warped / (62f * scale / detail));
                float fine = noise.snoise(
                    warped / (27f * scale / detail) + new float3(13.7f, -5.9f, 21.3f));
                float folded = 1f - math.abs(Gyroid(
                    warped / (19f * scale / math.sqrt(detail))));
                folded = folded * 2f - 1f;
                float arch = math.pow(math.saturate(1f - math.abs(coarse)), 3f);
                arch = arch * 2f - 1f;

                // Fast 3D Worley F1 is enough here: only small cell cores subtract density.
                // The thresholded subtraction creates chipped ledges rather than a uniform
                // cellular texture, and reuses the same sample for broad material patches.
                float2 voronoi = noise.cellular2x2x2(
                    warped / (46f * scale / math.sqrt(detail)) +
                    new float3(7.1f, -11.3f, 19.7f));
                float fracture = math.saturate((0.43f - voronoi.x) * 4.2f);
                fracture *= fracture * (3f - 2f * fracture);

                float density =
                    coarse * 0.43f +
                    fine * 0.25f +
                    folded * 0.14f +
                    arch * 0.18f -
                    fracture * (0.36f * VoronoiFractureStrength);

                return new RockSample
                {
                    Density = density,
                    Geology = coarse * 0.82f + fine * 0.18f
                };
            }

            private void WriteMonumentColumn(
                SectorHandle sector,
                int x,
                int z,
                int sectorMinY,
                int sectorMaxY,
                float2 worldPosition,
                ref long voxelWrites)
            {
                float2 delta = worldPosition - WorldCenter;
                float radius = math.length(delta);
                if (radius > MonumentRadius * 1.36f)
                {
                    return;
                }

                int monumentHeight = math.max(1, MonumentTop - MonumentBase);
                int fromY = math.max(MonumentBase, sectorMinY);
                int toY = math.min(MonumentTop, sectorMaxY);
                float angle = math.atan2(delta.y, delta.x);
                const float tau = math.PI * 2f;
                float detail = math.max(0f, MonumentFractalDetail);

                for (int wy = fromY; wy <= toY; wy++)
                {
                    float t = (wy - MonumentBase) / (float)monumentHeight;
                    float3 baseQ = new float3(
                        delta.x,
                        wy - MonumentBase,
                        delta.y) / MonumentCellScale;
                    float warp = noise.snoise(
                        baseQ * 0.19f + SeedOffset * 0.0019f);
                    float taper = math.pow(math.saturate(1f - t), 0.7f);
                    float targetRadius =
                        MonumentRadius * (0.085f + 0.915f * taper) *
                        (1f +
                         math.sin(t * tau * 3f) * 0.055f +
                         warp * (0.032f * detail));
                    float bandHalfWidth = math.lerp(
                        MonumentRadius * 0.16f,
                        math.max(7f, MonumentRadius * 0.045f),
                        t) * (1f + warp * (0.11f * detail));
                    float radialDistance = math.abs(radius - targetRadius);
                    if (radialDistance > bandHalfWidth)
                    {
                        continue;
                    }

                    float3 q = baseQ + new float3(
                        warp,
                        math.sin(warp * 2.43f),
                        math.cos(warp * 2.17f)) * (1.25f + detail * 0.24f);

                    float coarseGyroid = Gyroid(q);
                    float fineGyroid = Gyroid(
                        q * 2.03f + new float3(1.7f, -2.1f, 0.9f));
                    float microGyroid = Gyroid(
                        q * 4.07f + new float3(-2.4f, 0.8f, 3.1f));
                    float field = math.abs(
                        coarseGyroid +
                        fineGyroid * 0.36f +
                        microGyroid * (0.12f * detail));
                    float envelope = 1f - radialDistance / bandHalfWidth;
                    float threshold =
                        MonumentThickness *
                        (0.75f + envelope * 0.36f) *
                        (1f + warp * 0.1f * detail);

                    // Subtract sparse Voronoi cores from the sheet for fractured rims and
                    // windows. The structural ribs remain intact across those voids.
                    float2 monumentCells = noise.cellular2x2x2(
                        q * 0.53f + SeedOffset * 0.0041f);
                    float chip = math.saturate((0.4f - monumentCells.x) * 4.4f);
                    chip *= chip * (3f - 2f * chip);
                    float fracturedField =
                        field + chip * threshold * (1.35f * detail);

                    // Six twisting ribs and sparse Cantor levels make the porous field read
                    // as one structure without a regular horizontal stripe pattern.
                    float ribArcDistance =
                        math.abs(math.sin(angle * 3f + t * tau * 4.5f)) *
                        math.max(targetRadius, 1f);
                    bool rib = radialDistance <= 1.8f && ribArcDistance <= 2.6f;
                    float ringDistance = DistanceToCantorLevel(t) * monumentHeight;
                    bool ring = ringDistance <= 1.15f && radialDistance <= 1.7f;
                    bool gyroidSurface = fracturedField <= threshold;

                    if (!gyroidSurface && !rib && !ring)
                    {
                        continue;
                    }

                    ushort block;
                    bool rareLight =
                        gyroidSurface &&
                        fracturedField <= threshold * 0.13f &&
                        (((int)math.floor(t * 96f) + (int)math.floor(angle * 7f)) & 15) == 0;
                    if (rareLight)
                    {
                        block = Emissive;
                    }
                    else if (rib || ring)
                    {
                        block = MonumentFrame;
                    }
                    else
                    {
                        block = warp > 0.08f ? MonumentLight : MonumentDark;
                    }

                    sector.SetBlock(x, wy - sectorMinY, z, new Block(block));
                    voxelWrites++;
                }
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static float Gyroid(float3 p)
            {
                return math.sin(p.x) * math.cos(p.y) +
                       math.sin(p.y) * math.cos(p.z) +
                       math.sin(p.z) * math.cos(p.x);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static float DistanceToCantorLevel(float value)
            {
                float distance = math.min(
                    math.abs(value - 1f / 3f),
                    math.abs(value - 2f / 3f));
                distance = math.min(distance, math.abs(value - 1f / 9f));
                distance = math.min(distance, math.abs(value - 2f / 9f));
                distance = math.min(distance, math.abs(value - 7f / 9f));
                return math.min(distance, math.abs(value - 8f / 9f));
            }
        }
    }
}
