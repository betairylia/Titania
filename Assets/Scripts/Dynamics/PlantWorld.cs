using Titania;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Voxelis;
using Voxelis.Tick;
using VoxelisX;

namespace Dynamics
{
    /// <summary>
    /// Bit-encoding of a grass voxel's per-voxel state, stored in the Titania <see cref="Meta"/> slot
    /// (a 16-bit <c>short</c>). Only the low 9 bits are used, so an initialised grass is always a small
    /// positive value and the encoding never trips the sign bit.
    /// <code>
    ///   bits 0..2 : GrowthPotential (0..7)   — remaining height budget; each grown voxel gets parent-1
    ///   bits 3..6 : GrowthDirection (0..15)  — 1..9 index the 3x3 cells directly ABOVE (5 = straight up)
    ///   bit  7    : GrowFlower (0/1)          — may this voxel seed flowers beside it
    ///   bit  8    : Growth (0/1)              — the "is-growing" signal that climbs the stalk
    /// </code>
    /// A freshly placed grass gets GrowthPotential 2..7 and GrowthDirection 1..9 (never 0), so
    /// <c>data == 0</c> can safely be read as "not grass state" for non-grass voxels.
    /// </summary>
    public static class GrassMeta
    {
        public const int PotentialMask = 0x7;
        public const int DirShift = 3;
        public const int DirMask = 0xF;
        public const int FlowerBit = 1 << 7;
        public const int GrowthBit = 1 << 8;

        public static int GetPotential(short m) => m & PotentialMask;
        public static int GetDir(short m) => (m >> DirShift) & DirMask;
        public static bool GetFlower(short m) => (m & FlowerBit) != 0;
        public static bool GetGrowth(short m) => (m & GrowthBit) != 0;

        public static short Encode(int potential, int dir, bool flower, bool growth)
        {
            int v = (potential & PotentialMask)
                    | ((dir & DirMask) << DirShift)
                    | (flower ? FlowerBit : 0)
                    | (growth ? GrowthBit : 0);
            return (short)v;
        }

        public static short WithGrowth(short m, bool growth)
            => (short)(growth ? (m | GrowthBit) : (m & ~GrowthBit));

        /// <summary>
        /// Maps GrowthDirection 1..9 to the cell offset one layer ABOVE (dx,dz in {-1,0,1}, y = +1).
        /// Direction 5 is straight up; the other eight lean the stalk diagonally. Returns
        /// <c>int3.zero</c> for an out-of-range direction — callers detect this via <c>y == 0</c>.
        /// </summary>
        public static int3 DirOffset(int dir)
        {
            if (dir < 1 || dir > 9)
            {
                return int3.zero;
            }

            int i0 = dir - 1;
            int dx = (i0 % 3) - 1;
            int dz = (i0 / 3) - 1;
            return new int3(dx, 1, dz);
        }
    }

    /// <summary>
    /// Grass / flower ("Plants") cellular automaton. Runs on the automata stage next to
    /// <see cref="WireWorld"/>, over the same <c>BricksRequiredUpdate</c> set (the GeneralAutomata
    /// requireUpdate flag), and reads/writes only LOCAL entity voxels — grass grows within the entity
    /// it sits in, and per-voxel state lives in that entity's Meta slot (never alien-propagated).
    ///
    /// Per update, for each voxel:
    ///  1. [Electron trigger]   grass beside a wire electron head (0x81B8..0x81BF) -> Growth = 1.
    ///  2. [Signal climbs]      grass with potential > 0, whose growing lower-neighbour points at it -> Growth = 1.
    ///                          Growth otherwise decays to 0 every tick, so it is a pulse that travels one
    ///                          voxel per tick — roughly one voxel of growth per current pulse.
    ///  3. [Grass grows]        air that a lower grass (Growth = 1, potential > 0) points its
    ///                          GrowthDirection at -> becomes grass (potential-1, 50% inherit / 50% fresh
    ///                          direction, random GrowFlower, Growth = 0).
    ///  4. [Flower blooms]      air with a flowering, growing grass beside it (same Y) and grass directly
    ///                          overhead -> becomes a flower.
    ///
    /// Reads see committed (tick-start) state and writes land in the sector snapshot, so information
    /// moves exactly one voxel per tick, as the engine's automata contract expects.
    /// </summary>
    [BurstCompile]
    public struct PlantWorldJob : IJobParallelForDefer
    {
        public NativeArray<VoxelisXWorld.BrickInfo> brickInfos;

        public ushort grassId;
        public ushort flowerId;
        public float flowerProbability;
        public uint tickSeed;
        public SectorSlotId metaSlot;

        // Any wire subtype's electron-head variant lives in this id range (see WireWorld / BlockDefinitions).
        private const ushort ElecHeadLo = 0x81B8;
        private const ushort ElecHeadHi = 0x81BF;

        public void Execute(int index)
        {
            VoxelisXWorld.BrickInfo brickInfo = brickInfos[index];
            SectorHandle workingSector = brickInfo.Sector;
            var reader = new SectorNeighborhoodReaderHelper(brickInfo.Sector, brickInfo.Neighbors);

            for (int x = 0; x < 8; x++)
            {
                for (int y = 0; y < 8; y++)
                {
                    for (int z = 0; z < 8; z++)
                    {
                        int3 p = brickInfo.BrickOrigin + new int3(x, y, z);
                        ushort id = reader.GetBlock(p).id;

                        if (id == grassId)
                        {
                            UpdateGrass(p, ref reader, workingSector);
                        }
                        else if (id == 0)
                        {
                            UpdateAir(p, brickInfo, ref reader, workingSector);
                        }
                    }
                }
            }
        }

        private void UpdateGrass(int3 p, ref SectorNeighborhoodReaderHelper reader, SectorHandle working)
        {
            short meta = reader.GetSlot<Meta>(metaSlot, p).data;
            int potential = GrassMeta.GetPotential(meta);
            bool growth = GrassMeta.GetGrowth(meta);

            // Growth is a one-tick PULSE: it decays back to 0 every tick unless re-armed this tick, so
            // the signal travels up the stalk a voxel per tick (like a WireWorld electron) instead of
            // latching on. Re-armed by:
            //   Rule 1: a live current (electron head) lighting the grass, or
            //   Rule 2: a growing lower-neighbour pointing at it, while this voxel still has potential
            //           to spend (so the pulse dies at the tip and the stalk stops).
            // Net effect: roughly one voxel of growth per current pulse — drive it with a clock to grow.
            bool newGrowth = HasElecHeadNeighbor(p, ref reader)
                             || (potential > 0 && HasGrowingSourcePointingAt(p, ref reader, false, out _));

            if (newGrowth != growth)
            {
                working.SetSlot(metaSlot, p.x, p.y, p.z, new Meta { data = GrassMeta.WithGrowth(meta, newGrowth) });
            }
        }

        private void UpdateAir(int3 p, VoxelisXWorld.BrickInfo brickInfo, ref SectorNeighborhoodReaderHelper reader, SectorHandle working)
        {
            // Rule 3: grow one voxel of grass where a growing lower grass with spare potential is aimed.
            // Grass growth takes precedence over flowering for a contested air cell.
            if (HasGrowingSourcePointingAt(p, ref reader, true, out short sourceMeta))
            {
                int srcPotential = GrassMeta.GetPotential(sourceMeta);
                int srcDir = GrassMeta.GetDir(sourceMeta);

                int3 entityVoxel = brickInfo.SectorPos * Sector.SECTOR_SIZE_IN_BLOCKS + p;
                var rng = new Unity.Mathematics.Random(Seed(entityVoxel));

                int newPotential = srcPotential - 1;                                     // >= 0 (source had potential > 0)
                int newDir = rng.NextFloat() < 0.5f ? srcDir : rng.NextInt(1, 10);       // 50% inherit / 50% fresh 1..9
                bool newFlower = rng.NextFloat() < flowerProbability;

                working.SetBlock(p.x, p.y, p.z, new Block(grassId));
                working.SetSlot(metaSlot, p.x, p.y, p.z,
                    new Meta { data = GrassMeta.Encode(newPotential, newDir, newFlower, false) });
                return;
            }

            // Rule 4: bloom a flower in a sheltered pocket — a flowering, growing grass beside it (same
            // Y) with grass directly overhead.
            if (reader.GetBlock(p + new int3(0, 1, 0)).id != grassId)
            {
                return;
            }

            if (IsFloweringGrass(p + new int3(1, 0, 0), ref reader)
                || IsFloweringGrass(p + new int3(-1, 0, 0), ref reader)
                || IsFloweringGrass(p + new int3(0, 0, 1), ref reader)
                || IsFloweringGrass(p + new int3(0, 0, -1), ref reader))
            {
                working.SetBlock(p.x, p.y, p.z, new Block(flowerId));
            }
        }

        private bool HasElecHeadNeighbor(int3 p, ref SectorNeighborhoodReaderHelper reader)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        if (dx == 0 && dy == 0 && dz == 0)
                        {
                            continue;
                        }

                        ushort nid = reader.GetBlock(p + new int3(dx, dy, dz)).id;
                        if (nid >= ElecHeadLo && nid <= ElecHeadHi)
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// True if one of the nine cells a layer below <paramref name="p"/> holds a grass whose Growth
        /// signal is set and whose GrowthDirection points exactly at <paramref name="p"/>. This is the
        /// shared "who grew me / who feeds my signal" query for the climb (rule 2) and grow (rule 3)
        /// rules; it follows the stalk even when it leans.
        /// </summary>
        private bool HasGrowingSourcePointingAt(int3 p, ref SectorNeighborhoodReaderHelper reader,
            bool requireSourcePotential, out short sourceMeta)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dz = -1; dz <= 1; dz++)
                {
                    int3 sp = p + new int3(dx, -1, dz);
                    if (reader.GetBlock(sp).id != grassId)
                    {
                        continue;
                    }

                    short sm = reader.GetSlot<Meta>(metaSlot, sp).data;
                    if (!GrassMeta.GetGrowth(sm))
                    {
                        continue;
                    }

                    if (requireSourcePotential && GrassMeta.GetPotential(sm) <= 0)
                    {
                        continue;
                    }

                    int3 off = GrassMeta.DirOffset(GrassMeta.GetDir(sm));
                    if (off.y != 1)
                    {
                        continue; // direction 0 / out of range: this grass isn't aimed anywhere
                    }

                    int3 target = sp + off;
                    if (target.x == p.x && target.y == p.y && target.z == p.z)
                    {
                        sourceMeta = sm;
                        return true;
                    }
                }
            }

            sourceMeta = 0;
            return false;
        }

        private bool IsFloweringGrass(int3 q, ref SectorNeighborhoodReaderHelper reader)
        {
            if (reader.GetBlock(q).id != grassId)
            {
                return false;
            }

            short m = reader.GetSlot<Meta>(metaSlot, q).data;
            return GrassMeta.GetFlower(m) && GrassMeta.GetGrowth(m);
        }

        /// <summary>Per-voxel, per-tick deterministic seed so parallel growth stays reproducible.</summary>
        private uint Seed(int3 entityVoxel)
        {
            uint h = math.hash(entityVoxel);
            h ^= tickSeed * 0x9E3779B9u;
            h += 0x85EBCA6Bu + (h << 6) + (h >> 2);
            return h == 0u ? 0x9E3779B9u : h;
        }
    }

    /// <summary>
    /// Managed tick hook that schedules <see cref="PlantWorldJob"/> each automata tick. Registered from
    /// <see cref="TitaniaCore"/> after <see cref="WireWorld"/>; it chains (returns true) so the two
    /// automata never write the same sector snapshots concurrently.
    /// </summary>
    public class PlantWorld : ITickHook<VoxelisXWorld.AutomataStageInputs>
    {
        private readonly ushort grassId;
        private readonly ushort flowerId;
        private uint tickSeed;

        /// <summary>Chance a newly grown grass voxel can seed flowers (0..1); live-tunable from TitaniaCore.</summary>
        public float FlowerProbability;

        public PlantWorld(ushort grassId, ushort flowerId, float flowerProbability)
        {
            this.grassId = grassId;
            this.flowerId = flowerId;
            FlowerProbability = flowerProbability;
            tickSeed = 0x1234567u;
        }

        public bool Execute(VoxelisXWorld.AutomataStageInputs inputs, JobHandle stageStart, JobHandle chained,
            out JobHandle handle)
        {
            // Advance the per-tick seed (LCG step) so randomised growth varies from tick to tick while
            // staying deterministic within a tick.
            tickSeed = tickSeed * 1664525u + 1013904223u;

            var job = new PlantWorldJob
            {
                brickInfos = inputs.BricksRequiredUpdate.AsDeferredJobArray(),
                grassId = grassId,
                flowerId = flowerId,
                flowerProbability = math.saturate(FlowerProbability),
                tickSeed = tickSeed,
                metaSlot = (SectorSlotId)SectorSlots.TitaniaSectorSlots.Meta
            };
            handle = job.Schedule(inputs.BricksRequiredUpdate, 16, chained);

            return true; // chain after WireWorld: shared sector snapshots must not be written concurrently
        }
    }
}
