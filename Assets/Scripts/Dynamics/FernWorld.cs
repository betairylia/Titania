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
    /// Meta encoding for a "Voxel Fern" — a PLANT/FLOWER plant that grows itself from a single planted
    /// seed. It uses all 16 bits of the <see cref="Meta"/> slot. The plant builds itself from travelling
    /// growth tips (apical meristems): a stem tip climbs, shedding frond tips at its nodes; each tip
    /// leaves mature plant behind and advances one voxel per tick, so no tip lingers (growth terminates).
    /// <code>
    ///   bit 15    : Tip       — 1 = active growth meristem, 0 = mature / inert
    ///   bit 14    : IsFrond   — 1 = frond tip, 0 = stem tip
    ///   bits 11-13: FrondDir  — which of 8 diagonal-up directions a frond climbs (frond tips only)
    ///   bits 7-10 : Budget    — remaining length this tip will grow (drives height / frond taper)
    ///   bits 3-6  : Node      — stem node counter (stem tips only): how high we are, gates fronds
    ///   bits 0-2  : Genome    — per-plant random seed carried through every voxel for coherent variation
    /// </code>
    /// Mature voxels store Meta 0 (Tip clear) and are skipped by the automaton. FLOWER voxels (crown,
    /// leaflet tips, speckle) are always terminal. Because block ids separate this from the grass CA
    /// (GRASS vs PLANT/FLOWER), the two automata share the Meta slot without colliding.
    /// </summary>
    public static class FernMeta
    {
        public const int TipBit = 1 << 15;
        public const int FrondBit = 1 << 14;
        public const int FrondDirShift = 11;
        public const int FrondDirMask = 0x7;
        public const int BudgetShift = 7;
        public const int BudgetMask = 0xF;
        public const int NodeShift = 3;
        public const int NodeMask = 0xF;
        public const int GenomeShift = 0;
        public const int GenomeMask = 0x7;

        public const int FrondDirCount = 8;
        public const int MaxFrondLength = 4;

        // Meta.data is a signed short and the Tip bit is bit 15, so always decode through ushort.
        public static bool IsTip(short m) => ((ushort)m & TipBit) != 0;
        public static bool IsFrond(short m) => ((ushort)m & FrondBit) != 0;
        public static int FrondDir(short m) => ((ushort)m >> FrondDirShift) & FrondDirMask;
        public static int Budget(short m) => ((ushort)m >> BudgetShift) & BudgetMask;
        public static int Node(short m) => ((ushort)m >> NodeShift) & NodeMask;
        public static int Genome(short m) => ((ushort)m >> GenomeShift) & GenomeMask;

        public static short EncodeStemTip(int budget, int node, int genome)
        {
            int v = TipBit
                    | ((budget & BudgetMask) << BudgetShift)
                    | ((node & NodeMask) << NodeShift)
                    | (genome & GenomeMask);
            return (short)v;
        }

        public static short EncodeFrondTip(int frondDir, int budget, int genome)
        {
            int v = TipBit | FrondBit
                    | ((frondDir & FrondDirMask) << FrondDirShift)
                    | ((budget & BudgetMask) << BudgetShift)
                    | (genome & GenomeMask);
            return (short)v;
        }

        /// <summary>
        /// Diagonal up-and-out step a frond of the given direction climbs each tick — the 8 XZ compass
        /// directions, each lifted +1 in Y so fronds arch upward.
        /// </summary>
        public static int3 FrondOffset(int dir)
        {
            switch (dir & FrondDirMask)
            {
                case 0: return new int3(1, 1, 0);   // E
                case 1: return new int3(-1, 1, 0);  // W
                case 2: return new int3(0, 1, 1);   // N
                case 3: return new int3(0, 1, -1);  // S
                case 4: return new int3(1, 1, 1);   // NE
                case 5: return new int3(1, 1, -1);  // SE
                case 6: return new int3(-1, 1, 1);  // NW
                default: return new int3(-1, 1, -1); // SW
            }
        }

        /// <summary>
        /// Small, well-mixed hash of a node position + salt + genome. Drives the per-node random frond
        /// subset and per-frond length jitter, so the arrangement is irregular yet deterministic (no
        /// flicker) and varies per plant (genome) and per node (position).
        /// </summary>
        public static uint Hash(int3 pos, int salt, int genome)
        {
            uint h = math.hash(pos);
            h ^= (uint)salt * 0x9E3779B1u;
            h ^= (uint)genome * 0x85EBCA77u;
            h ^= h >> 15;
            h *= 2654435761u;
            h ^= h >> 13;
            return h;
        }
    }

    /// <summary>
    /// Voxel-fern growth automaton. Registered on the automata stage after <see cref="WireWorld"/> /
    /// <see cref="PlantWorld"/>; it chains (returns true) so it never writes the same sector snapshots
    /// concurrently. Reads are same-entity and local; committed-state in, snapshot out (one voxel/tick).
    ///
    /// Pull-based rules (each voxel decides its own next state from committed neighbours):
    ///  - a PLANT tip matures to inert plant this tick (frond tips may speckle to a FLOWER leaflet);
    ///  - air directly above a stem tip becomes the next stem tip (or the FLOWER crown at budget's end);
    ///  - air diagonally up-out of a stem tip becomes a frond tip, for a RANDOM SPARSE subset of the 8
    ///    directions (hashed per node), with a jittered length — irregular, feathery, never a fixed star;
    ///  - air ahead of a frond tip continues the frond (or caps it with a FLOWER leaflet tip).
    /// A single planted seed grows to completion in ~height + max-frond ticks, then goes dormant.
    /// </summary>
    [BurstCompile]
    public struct FernWorldJob : IJobParallelForDefer
    {
        public NativeArray<VoxelisXWorld.BrickInfo> brickInfos;

        public ushort plantId;
        public ushort flowerId;
        public int leafletThreshold; // 0..256: fraction of mature frond voxels that speckle to FLOWER
        public int frondThreshold;   // 0..256: per-node chance EACH of the 8 directions sheds a frond
        public SectorSlotId metaSlot;

        // Fronds only start a couple of nodes up, leaving a short bare trunk at the base.
        private const int FrondStartNode = 2;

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

                        if (id == plantId)
                        {
                            MatureTip(p, ref reader, workingSector);
                        }
                        else if (id == 0)
                        {
                            GrowAir(p, ref reader, workingSector);
                        }
                        // FLOWER voxels are terminal — nothing to do.
                    }
                }
            }
        }

        /// <summary>A PLANT growth tip does its one job — leave mature plant behind — then clears its Tip bit.</summary>
        private void MatureTip(int3 p, ref SectorNeighborhoodReaderHelper reader, SectorHandle working)
        {
            short m = reader.GetSlot<Meta>(metaSlot, p).data;
            if (!FernMeta.IsTip(m))
            {
                return; // already mature / inert
            }

            if (FernMeta.IsFrond(m) && IsLeaflet(p, FernMeta.Genome(m)))
            {
                working.SetBlock(p.x, p.y, p.z, new Block(flowerId)); // feathered leaflet along the frond
            }

            working.SetSlot(metaSlot, p.x, p.y, p.z, new Meta { data = 0 });
        }

        private void GrowAir(int3 p, ref SectorNeighborhoodReaderHelper reader, SectorHandle working)
        {
            // Rule 1: stem succession — the voxel directly above a stem tip.
            if (TryReadTip(p + new int3(0, -1, 0), ref reader, out short belowMeta, out bool belowFrond) && !belowFrond)
            {
                int budget = FernMeta.Budget(belowMeta);
                int genome = FernMeta.Genome(belowMeta);
                if (budget - 1 >= 1)
                {
                    PlaceTip(p, working, plantId, FernMeta.EncodeStemTip(budget - 1, FernMeta.Node(belowMeta) + 1, genome));
                }
                else
                {
                    PlaceTerminal(p, working); // FLOWER crown
                }

                return;
            }

            // Rule 2: frond spawn — diagonally up-out of a stem tip, for the sparse random subset of
            // directions this node sheds.
            for (int k = 0; k < FernMeta.FrondDirCount; k++)
            {
                int3 stemPos = p - FernMeta.FrondOffset(k);
                if (TryReadTip(stemPos, ref reader, out short stemMeta, out bool stemFrond) && !stemFrond)
                {
                    int node = FernMeta.Node(stemMeta);
                    int genome = FernMeta.Genome(stemMeta);
                    if (node >= FrondStartNode && FrondActive(stemPos, k, genome))
                    {
                        int fLen = FrondLength(FernMeta.Budget(stemMeta), stemPos, k, genome);
                        PlaceTip(p, working, plantId, FernMeta.EncodeFrondTip(k, fLen, genome));
                        return;
                    }
                }
            }

            // Rule 3: frond succession — the voxel ahead of a matching frond tip.
            for (int k = 0; k < FernMeta.FrondDirCount; k++)
            {
                int3 parentPos = p - FernMeta.FrondOffset(k);
                if (TryReadTip(parentPos, ref reader, out short frondMeta, out bool frondFrond)
                    && frondFrond && FernMeta.FrondDir(frondMeta) == k)
                {
                    int budget = FernMeta.Budget(frondMeta);
                    int genome = FernMeta.Genome(frondMeta);
                    if (budget - 1 >= 1)
                    {
                        PlaceTip(p, working, plantId, FernMeta.EncodeFrondTip(k, budget - 1, genome));
                    }
                    else
                    {
                        PlaceTerminal(p, working); // FLOWER leaflet tip
                    }

                    return;
                }
            }
        }

        /// <summary>Does this stem node shed a frond in direction <paramref name="k"/>? Sparse + irregular.</summary>
        private bool FrondActive(int3 stemPos, int k, int genome)
        {
            return (int)(FernMeta.Hash(stemPos, k, genome) & 0xFFu) < frondThreshold;
        }

        /// <summary>Frond length: tapered from the stem's remaining budget, with a per-frond -1/0/+1 jitter.</summary>
        private int FrondLength(int stemBudget, int3 stemPos, int k, int genome)
        {
            int baseLen = (stemBudget + 1) / 2;
            int jitter = (int)(FernMeta.Hash(stemPos, 101 + k, genome) % 3u) - 1;
            return math.clamp(baseLen + jitter, 1, FernMeta.MaxFrondLength);
        }

        private void PlaceTip(int3 p, SectorHandle working, ushort blockId, short meta)
        {
            working.SetBlock(p.x, p.y, p.z, new Block(blockId));
            working.SetSlot(metaSlot, p.x, p.y, p.z, new Meta { data = meta });
        }

        private void PlaceTerminal(int3 p, SectorHandle working)
        {
            working.SetBlock(p.x, p.y, p.z, new Block(flowerId));
            working.SetSlot(metaSlot, p.x, p.y, p.z, new Meta { data = 0 });
        }

        private bool TryReadTip(int3 pos, ref SectorNeighborhoodReaderHelper reader, out short meta, out bool isFrond)
        {
            meta = 0;
            isFrond = false;
            if (reader.GetBlock(pos).id != plantId)
            {
                return false;
            }

            meta = reader.GetSlot<Meta>(metaSlot, pos).data;
            if (!FernMeta.IsTip(meta))
            {
                return false;
            }

            isFrond = FernMeta.IsFrond(meta);
            return true;
        }

        private bool IsLeaflet(int3 p, int genome)
        {
            uint h = math.hash(p) ^ ((uint)genome * 2654435761u);
            return (int)(h & 0xFFu) < leafletThreshold;
        }
    }

    /// <summary>
    /// Managed tick hook that schedules <see cref="FernWorldJob"/> each automata tick. Registered from
    /// <see cref="TitaniaCore"/> after the other automata; chains so shared snapshots are never written
    /// concurrently. Seeds are planted via the BreakPlace tool (placing a PLANT block).
    /// </summary>
    public class FernWorld : ITickHook<VoxelisXWorld.AutomataStageInputs>
    {
        private readonly ushort plantId;
        private readonly ushort flowerId;

        /// <summary>Fraction of mature frond voxels that speckle into FLOWER leaflets (0..1); live-tunable.</summary>
        public float LeafletChance;

        /// <summary>Per-node chance each of the 8 directions sheds a frond (0..1) — openness / featheriness.</summary>
        public float FrondDensity;

        public FernWorld(ushort plantId, ushort flowerId, float leafletChance, float frondDensity)
        {
            this.plantId = plantId;
            this.flowerId = flowerId;
            LeafletChance = leafletChance;
            FrondDensity = frondDensity;
        }

        public bool Execute(VoxelisXWorld.AutomataStageInputs inputs, JobHandle stageStart, JobHandle chained,
            out JobHandle handle)
        {
            var job = new FernWorldJob
            {
                brickInfos = inputs.BricksRequiredUpdate.AsDeferredJobArray(),
                plantId = plantId,
                flowerId = flowerId,
                leafletThreshold = (int)(math.saturate(LeafletChance) * 256f),
                frondThreshold = (int)(math.saturate(FrondDensity) * 256f),
                metaSlot = (SectorSlotId)SectorSlots.TitaniaSectorSlots.Meta
            };
            handle = job.Schedule(inputs.BricksRequiredUpdate, 16, chained);

            return true; // chain after the other automata: shared snapshots must not be written concurrently
        }
    }
}
