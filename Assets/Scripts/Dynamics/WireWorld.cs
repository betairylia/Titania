using System;
using Titania;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Caelix;
using Caelix.Simulation;
using Caelix.Tick;
using Caelix.Utils;

namespace Dynamics
{
    /// <summary>
    /// Bit-encoding of the WireWorld voxel states, shared by every wire subtype.
    ///
    /// Every wire block packs its state + subtype into the LOW byte of the 16-bit block id
    /// (the high byte carries the opaque flag / material index and may differ per subtype and
    /// even per state — the bright "head" variant of a glassy chime is opaque while its idle
    /// body is transparent — so classification must look at the low byte only):
    /// <code>
    ///   idle : 0xA8..0xAF   (group 0xA8)   — conductor / unpowered
    ///   head : 0xB8..0xBF   (group 0xB8)   — electron head (the current)
    ///   tail : 0xB0..0xB7   (group 0xB0)   — electron tail (just behind the head)
    ///   low 3 bits (0x07)   = subtype: 0 = conductor, 1 = motor, 2 = rootstone, 3..7 = chimes
    /// </code>
    /// The head/idle/tail predicates are the extensible part: any future wire subtype whose head
    /// variant lands in the 0xB8..0xBF group is automatically counted as a current source ("valid
    /// tail") for motor thrust, without touching this file.
    ///
    /// Conductor and motor states keep one high byte. Chime states use explicit high-byte rules because
    /// their bright head variants are opaque while their idle and tail variants are transparent.
    /// </summary>
    public static class WireBits
    {
        public const int GroupMask = 0xF8;   // isolates the state group within the low byte
        public const int IdleGroup = 0xA8;
        public const int HeadGroup = 0xB8;
        public const int TailGroup = 0xB0;
        public const int HighByteMask = 0xFF00;
        public const int SubtypeMask = 0x07;

        public const int ConductorSubtype = 0;
        public const int MotorSubtype = 1;
        public const int CoreSubtype = 2;
        public const int FirstPrimeChimeSubtype = 3;
        public const int LastPrimeChimeSubtype = 7;

        // Plain static helpers: Burst inlines them into the job's compiled call tree.
        public static bool IsHead(ushort id) => (id & GroupMask) == HeadGroup;

        public static bool IsTail(ushort id) => (id & GroupMask) == TailGroup;

        public static bool IsIdle(ushort id) => (id & GroupMask) == IdleGroup;

        public static int Subtype(ushort id) => id & SubtypeMask;

        /// <summary>Returns true for every wire subtype, including the core and five chimes.</summary>
        public static bool IsConductingSubtype(int subtype)
            => subtype >= ConductorSubtype && subtype <= LastPrimeChimeSubtype;

        public static bool IsChimeSubtype(int subtype)
            => subtype >= CoreSubtype && subtype <= LastPrimeChimeSubtype;

        /// <summary>Rebuilds an id in the given state group, preserving the block's high byte and subtype.</summary>
        public static ushort WithGroup(ushort id, int group)
            => (ushort)((id & HighByteMask) | group | (id & SubtypeMask));

        /// <summary>Returns the explicit block id for a wire subtype and state.</summary>
        public static ushort WithState(ushort id, int group)
        {
            int subtype = Subtype(id);
            if (!IsChimeSubtype(subtype))
            {
                return WithGroup(id, group);
            }

            int highByte = group == HeadGroup || subtype == CoreSubtype ? 0x8100 : 0x0100;
            return (ushort)(highByte | group | subtype);
        }
    }

    /// <summary>
    /// Packed 11-limit just-intonation state stored in the 16-bit voxel Meta slot.
    /// Bit 15 is the operation (1 = add, 0 = subtract). The other fields store biased exponents.
    /// </summary>
    public static class ChimeMeta
    {
        public const ushort AddBit = 0x8000;
        public const ushort DataMask = 0x7FFF;

        public static bool IsAdd(short meta) => ((ushort)meta & AddBit) != 0;

        public static short Zero(bool add) => (short)(0x2B77 | (add ? AddBit : 0));

        public static int GetExponent(short meta, int primeIndex)
        {
            int shift = FieldShift(primeIndex);
            return (((ushort)meta >> shift) & FieldMask(primeIndex)) - FieldBase(primeIndex);
        }

        public static short Sum(short first, short second, bool add)
        {
            int packed = 0;
            for (int i = 0; i < 5; i++)
            {
                int exponent = GetExponent(first, i) + GetExponent(second, i);
                int literal = math.clamp(exponent + FieldBase(i), 0, FieldMask(i));
                packed |= literal << FieldShift(i);
            }

            return (short)(packed | (add ? AddBit : 0));
        }

        public static short WithOperation(short meta, bool add)
            => (short)(((ushort)meta & DataMask) | (add ? AddBit : 0));

        public static short ApplyPrime(short meta, int primeIndex)
        {
            bool add = IsAdd(meta);
            int exponent = GetExponent(meta, primeIndex) + (add ? 1 : -1);
            int shift = FieldShift(primeIndex);
            int fieldMask = FieldMask(primeIndex) << shift;
            int literal = math.clamp(exponent + FieldBase(primeIndex), 0, FieldMask(primeIndex));
            int packed = ((ushort)meta & ~fieldMask) | (literal << shift);
            return (short)packed;
        }

        private static int FieldShift(int primeIndex)
        {
            switch (primeIndex)
            {
                case 0: return 0;
                case 1: return 4;
                case 2: return 8;
                case 3: return 11;
                default: return 13;
            }
        }

        private static int FieldMask(int primeIndex)
            => primeIndex < 2 ? 0xF : primeIndex == 2 ? 0x7 : 0x3;

        private static int FieldBase(int primeIndex)
            => primeIndex < 2 ? 7 : primeIndex == 2 ? 3 : 1;

        public static double Frequency(short meta, double baseFrequency)
        {
            double frequency = baseFrequency;
            frequency *= Math.Pow(2.0, GetExponent(meta, 0));
            frequency *= Math.Pow(3.0, GetExponent(meta, 1));
            frequency *= Math.Pow(5.0, GetExponent(meta, 2));
            frequency *= Math.Pow(7.0, GetExponent(meta, 3));
            frequency *= Math.Pow(11.0, GetExponent(meta, 4));
            return frequency;
        }
    }

    /// <summary>
    /// One motor-wire thrust to apply to a body, emitted by <see cref="WireWorldJob"/> when a motor
    /// cell energizes (idle → head). Consumed on the main thread and pushed into the world's force
    /// command stream. All vectors are world-space.
    /// </summary>
    public struct MotorEvent
    {
        public Guid128 EntityId;
        public float3 WorldPosition;
        public float3 WorldDir; // world-space, un-normalized (Σ motorPos - sourcePos). ~0 if sources cancel.
    }

    public struct ChimeNoteEvent
    {
        public float3 WorldPosition;
        public short Meta;
    }

    [BurstCompile]
    public struct WireWorldJob : IJobParallelForDefer
    {
        public NativeArray<CaelixWorld.BrickInfo> brickInfos;
        [ReadOnly] public AutomataReadContext ctx;

        /// <summary>Motor thrusts produced this tick; drained next tick into the force command stream.</summary>
        public NativeQueue<MotorEvent>.ParallelWriter motorEvents;
        public NativeQueue<ChimeNoteEvent>.ParallelWriter noteEvents;
        public SectorSlotId metaSlot;

        public void Execute(int index)
        {
            CaelixWorld.BrickInfo brickInfo = brickInfos[index];
            SectorHandle workingSector = brickInfo.Sector;

            VoxelNeighborhoodReader reader = ctx.CreateReader(brickInfo);
            var localReader = new SectorNeighborhoodReaderHelper(brickInfo.Sector, brickInfo.Neighbors);

            for (int x = 0; x < 8; x++)
            {
                for (int y = 0; y < 8; y++)
                {
                    for (int z = 0; z < 8; z++)
                    {
                        int3 blockPos = brickInfo.BrickOrigin + new int3(x, y, z);
                        ushort currentId = reader.GetLocalBlock(blockPos).id;

                        ushort nextId = NextState(currentId, blockPos, brickInfo, ref reader, ref localReader,
                            out bool motorFired, out int3 motorDirLocal, out bool writeMeta, out short nextMeta);

                        workingSector.SetBlock(blockPos.x, blockPos.y, blockPos.z, new Block(nextId));
                        if (writeMeta)
                        {
                            workingSector.SetSlot(metaSlot, blockPos.x, blockPos.y, blockPos.z,
                                new Meta { data = nextMeta });
                        }

                        if (motorFired)
                        {
                            EmitMotorThrust(brickInfo, blockPos, motorDirLocal);
                        }
                    }
                }
            }
        }

        private void EmitMotorThrust(CaelixWorld.BrickInfo brickInfo, int3 sectorLocalVoxel, int3 dirLocal)
        {
            int3 entityLocalVoxel = brickInfo.SectorPos * Sector.SECTOR_SIZE_IN_BLOCKS + sectorLocalVoxel;
            float3 worldPos = math.transform(brickInfo.LocalToWorld, entityLocalVoxel + new float3(0.5f));
            // Direction is in the entity's local voxel frame; rotate it into world space so the thrust
            // tracks the structure as it tumbles. Magnitude/normalisation is applied at drain time so the
            // impulse stays live-tunable and cancelled (near-zero) directions can be reported.
            float3 worldDir = math.rotate(brickInfo.LocalToWorld.rot, new float3(dirLocal.x, dirLocal.y, dirLocal.z));

            motorEvents.Enqueue(new MotorEvent
            {
                EntityId = brickInfo.EntityId,
                WorldPosition = worldPos,
                WorldDir = worldDir
            });
        }

        /// <summary>
        /// Advances one cell with the classic WireWorld state rule. Chimes also calculate their
        /// just-intonation metadata on the idle-to-head edge.
        /// </summary>
        private ushort NextState(
            ushort currentId,
            int3 blockPos,
            CaelixWorld.BrickInfo brickInfo,
            ref VoxelNeighborhoodReader reader,
            ref SectorNeighborhoodReaderHelper localReader,
            out bool motorFired,
            out int3 motorDirLocal,
            out bool writeMeta,
            out short nextMeta)
        {
            motorFired = false;
            motorDirLocal = int3.zero;
            writeMeta = false;
            nextMeta = 0;

            if (currentId == 0)
            {
                return 0; // air
            }

            if (WireBits.IsHead(currentId))
            {
                int subtype = WireBits.Subtype(currentId);
                return WireBits.IsConductingSubtype(subtype)
                    ? WireBits.WithState(currentId, WireBits.TailGroup)
                    : currentId;
            }

            if (WireBits.IsTail(currentId))
            {
                int subtype = WireBits.Subtype(currentId);
                return WireBits.IsConductingSubtype(subtype)
                    ? WireBits.WithState(currentId, WireBits.IdleGroup)
                    : currentId;
            }

            if (WireBits.IsIdle(currentId))
            {
                int subtype = WireBits.Subtype(currentId);
                if (!WireBits.IsConductingSubtype(subtype))
                {
                    return currentId;
                }

                // Count head neighbours (any wire subtype counts as a source) and accumulate the
                // current-flow direction = sum of (motorPos - sourcePos) over those sources.
                int headCount = 0;
                int3 dirSum = int3.zero;
                int chimeCount = 0;
                short firstChimeMeta = 0;
                short secondChimeMeta = 0;
                float3 firstChimeWorldPos = float3.zero;
                float3 secondChimeWorldPos = float3.zero;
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

                            int3 d = new int3(dx, dy, dz);
                            int3 neighborPos = blockPos + d;
                            ushort neighborId = reader.GetBlock(neighborPos).id;
                            if (WireBits.IsHead(neighborId))
                            {
                                headCount++;
                                dirSum -= d; // motorPos - neighborPos = -d, points along current flow

                                if (WireBits.IsChimeSubtype(WireBits.Subtype(neighborId)) && chimeCount < 2)
                                {
                                    short meta = ReadMeta(brickInfo, neighborPos, ref localReader,
                                        out float3 chimeWorldPos);
                                    if (chimeCount == 0)
                                    {
                                        firstChimeMeta = meta;
                                        firstChimeWorldPos = chimeWorldPos;
                                    }
                                    else
                                    {
                                        secondChimeMeta = meta;
                                        secondChimeWorldPos = chimeWorldPos;
                                    }

                                    chimeCount++;
                                }
                            }
                        }
                    }
                }

                bool becomesHead = headCount == 1 || headCount == 2;
                if (!becomesHead)
                {
                    return currentId; // stays idle
                }

                if (subtype == WireBits.MotorSubtype)
                {
                    motorFired = true;
                    motorDirLocal = dirSum;
                }

                if (subtype == WireBits.ConductorSubtype)
                {
                    if (chimeCount >= 1)
                    {
                        EmitNote(firstChimeWorldPos, firstChimeMeta);
                    }

                    if (chimeCount == 2)
                    {
                        EmitNote(secondChimeWorldPos, secondChimeMeta);
                    }
                }
                else if (WireBits.IsChimeSubtype(subtype))
                {
                    short input;
                    if (chimeCount == 0)
                    {
                        input = ChimeMeta.Zero(add: true);
                    }
                    else if (chimeCount == 1)
                    {
                        input = firstChimeMeta;
                    }
                    else if (ChimeMeta.IsAdd(firstChimeMeta) != ChimeMeta.IsAdd(secondChimeMeta))
                    {
                        bool firstIsAdd = ChimeMeta.IsAdd(firstChimeMeta);
                        input = firstIsAdd ? firstChimeMeta : secondChimeMeta;
                        EmitNote(
                            firstIsAdd ? secondChimeWorldPos : firstChimeWorldPos,
                            firstIsAdd ? secondChimeMeta : firstChimeMeta);
                    }
                    else
                    {
                        input = ChimeMeta.Sum(firstChimeMeta, secondChimeMeta,
                            ChimeMeta.IsAdd(firstChimeMeta));
                    }

                    nextMeta = subtype == WireBits.CoreSubtype
                        ? ChimeMeta.WithOperation(input, add: false)
                        : ChimeMeta.ApplyPrime(input, subtype - WireBits.FirstPrimeChimeSubtype);
                    writeMeta = true;
                }

                return WireBits.WithState(currentId, WireBits.HeadGroup);
            }

            return currentId; // not a wire block — leave as-is
        }

        private short ReadMeta(
            CaelixWorld.BrickInfo brickInfo,
            int3 sectorLocalVoxel,
            ref SectorNeighborhoodReaderHelper localReader,
            out float3 worldPosition)
        {
            int3 selfLocalVoxel = brickInfo.SectorPos * Sector.SECTOR_SIZE_IN_BLOCKS + sectorLocalVoxel;
            worldPosition = math.transform(brickInfo.LocalToWorld, selfLocalVoxel + new float3(0.5f));
            if (!localReader.GetBlock(sectorLocalVoxel).isEmpty)
            {
                return localReader.GetSlot<Meta>(metaSlot, sectorLocalVoxel).data;
            }

            NativeArray<AlienEntityView> aliens = ctx.AlienQuery.EntitiesInDeterministicOrder;
            for (int i = 0; i < aliens.Length; i++)
            {
                AlienEntityView alien = aliens[i];
                if (alien.EntityId == brickInfo.EntityId || !alien.ContainsWorldPoint(worldPosition))
                {
                    continue;
                }

                float3 alienLocalPoint = math.mul(alien.WorldToLocal, new float4(worldPosition, 1f)).xyz;
                int3 alienVoxel = (int3)math.floor(alienLocalPoint);
                int sectorShift = Sector.SHIFT_IN_BLOCKS + Sector.SHIFT_IN_BRICKS;
                int3 sectorPos = alienVoxel >> sectorShift;
                if (!alien.Sectors.TryGetValue(sectorPos, out SectorHandle sector))
                {
                    continue;
                }

                int mask = Sector.BRICK_MASK | (Sector.SECTOR_MASK << Sector.SHIFT_IN_BLOCKS);
                int x = alienVoxel.x & mask;
                int y = alienVoxel.y & mask;
                int z = alienVoxel.z & mask;
                if (!sector.GetBlock(x, y, z).isEmpty)
                {
                    worldPosition = math.transform(alien.LocalToWorld, alienVoxel + new float3(0.5f));
                    return sector.GetSlot<Meta>(metaSlot, x, y, z).data;
                }
            }

            return 0;
        }

        private void EmitNote(float3 worldPosition, short meta)
        {
            noteEvents.Enqueue(new ChimeNoteEvent
            {
                WorldPosition = worldPosition,
                Meta = meta
            });
        }
    }

    public class WireWorld : ITickHook<CaelixWorld.AutomataStageInputs>, IDisposable
    {
        private readonly CaelixWorld world;
        private readonly ChimeAudioSystem chimeAudio;
        private NativeQueue<MotorEvent> motorEvents;
        private NativeQueue<ChimeNoteEvent> noteEvents;

        /// <summary>Per-rising-edge impulse magnitude for motor wires; live-tunable from TitaniaCore.</summary>
        public float MotorImpulse;

        /// <summary>Logs, per tick, how many motor thrusts fired and why any were dropped.</summary>
        public bool DebugMotor;

        public WireWorld(
            CaelixWorld world,
            float motorImpulse,
            float chimeBaseFrequency,
            FmInstrumentSettings chimeInstrument)
        {
            this.world = world;
            MotorImpulse = motorImpulse;
            motorEvents = new NativeQueue<MotorEvent>(Allocator.Persistent);
            noteEvents = new NativeQueue<ChimeNoteEvent>(Allocator.Persistent);
            chimeAudio = new ChimeAudioSystem(chimeBaseFrequency, chimeInstrument);
            ValidateWireEncoding();
        }

        public bool Execute(CaelixWorld.AutomataStageInputs inputs, JobHandle stageStart, JobHandle chained,
            out JobHandle handle)
        {
            // Drain the PREVIOUS tick's motor thrusts (that job has long completed) into the world's
            // force command stream, which applies them pre-step THIS tick. Net effect: motor thrust
            // lands one tick (~1/TPS) after the rising edge — imperceptible, and it keeps the whole
            // thing on the existing force pipeline with no engine changes and no capacity guessing.
            DrainMotorEvents();
            DrainNoteEvents();

            var job = new WireWorldJob
            {
                brickInfos = inputs.BricksRequiredUpdate.AsDeferredJobArray(),
                ctx = inputs.ReadContext,
                motorEvents = motorEvents.AsParallelWriter(),
                noteEvents = noteEvents.AsParallelWriter(),
                metaSlot = (SectorSlotId)SectorSlots.TitaniaSectorSlots.Meta
            };
            handle = job.Schedule(inputs.BricksRequiredUpdate, 32, chained);

            return true;
        }

        /// <summary>Consumes completed Burst waveforms and starts their 3D voices on the main thread.</summary>
        public void UpdateAudio()
        {
            chimeAudio.Update();
        }

        public void SetChimeInstrument(float baseFrequency, FmInstrumentSettings instrument)
        {
            chimeAudio.SetInstrument(baseFrequency, instrument);
        }

        private void DrainNoteEvents()
        {
            while (noteEvents.TryDequeue(out ChimeNoteEvent note))
            {
                chimeAudio.Play(note.Meta, note.WorldPosition);
            }
        }

        private void DrainMotorEvents()
        {
            if (!motorEvents.IsCreated)
            {
                return;
            }

            VoxelBodyForceCommandStream forces = world != null
                ? CaelixPhysicsWorld.instance.BodyForceCommands
                : null;
            if (forces == null)
            {
                motorEvents.Clear();
                return;
            }

            int fired = 0, applied = 0, cancelled = 0, noDynamicBody = 0;
            while (motorEvents.TryDequeue(out MotorEvent e))
            {
                fired++;

                float lenSq = math.lengthsq(e.WorldDir);
                if (lenSq < 1e-8f)
                {
                    cancelled++; // opposing sources cancelled: no net current direction, no thrust
                    continue;
                }

                if (DebugMotor && !HasDynamicBody(e.EntityId))
                {
                    noDynamicBody++; // force will be silently ignored downstream (static / no body)
                }

                float3 force = e.WorldDir * (MotorImpulse / math.sqrt(lenSq));
                forces.AddForceAtPosition(e.EntityId, force, e.WorldPosition, VoxelBodyForceMode.Impulse);
                applied++;
            }

            if (DebugMotor && fired > 0)
            {
                UnityEngine.Debug.Log(
                    $"[MotorWire] fired={fired} applied={applied} cancelled(no-net-dir)={cancelled} " +
                    $"targets-with-no-dynamic-body={noDynamicBody} impulse={MotorImpulse}");
            }
        }

        private bool HasDynamicBody(Guid128 entityId)
        {
            return world != null
                   && world.entities.TryGetValue(entityId, out VoxelEntity e)
                   && !e.IsStatic
                   && CaelixPhysicsWorld.instance.Bodies.TryGetValue(entityId, out VoxelBody body)
                   && body != null
                   && body.enabled;
        }

        /// <summary>
        /// Verifies the known wire blocks actually follow the low-byte state encoding this CA relies on.
        /// The usual failure is a stale generated BlockDefinitions (edited BlockDefinitions.csv without
        /// re-running the generator), which leaves conductor/spark ids on their legacy color values and
        /// silently stops every wire — including motors — from being recognised.
        /// </summary>
        private static void ValidateWireEncoding()
        {
            CheckWire("CONDUCTOR", Blocks.CONDUCTOR.id, WireBits.IdleGroup, WireBits.ConductorSubtype);
            CheckWire("ELEC_HEAD", Blocks.ELEC_HEAD.id, WireBits.HeadGroup, WireBits.ConductorSubtype);
            CheckWire("ELEC_TAIL", Blocks.ELEC_TAIL.id, WireBits.TailGroup, WireBits.ConductorSubtype);
            CheckWire("MOTOR", Blocks.MOTOR.id, WireBits.IdleGroup, WireBits.MotorSubtype);
            CheckWire("MOTOR_H", Blocks.MOTOR_H.id, WireBits.HeadGroup, WireBits.MotorSubtype);
            CheckWire("MOTOR_T", Blocks.MOTOR_T.id, WireBits.TailGroup, WireBits.MotorSubtype);
            CheckWire("M_CORE", Blocks.M_CORE.id, WireBits.IdleGroup, WireBits.CoreSubtype);
            CheckWire("M_CORE_H", Blocks.M_CORE_H.id, WireBits.HeadGroup, WireBits.CoreSubtype);
            CheckWire("M_CORE_T", Blocks.M_CORE_T.id, WireBits.TailGroup, WireBits.CoreSubtype);
            CheckWire("M_2X", Blocks.M_2X.id, WireBits.IdleGroup, 3);
            CheckWire("M_2X_H", Blocks.M_2X_H.id, WireBits.HeadGroup, 3);
            CheckWire("M_2X_T", Blocks.M_2X_T.id, WireBits.TailGroup, 3);
            CheckWire("M_3X", Blocks.M_3X.id, WireBits.IdleGroup, 4);
            CheckWire("M_3X_H", Blocks.M_3X_H.id, WireBits.HeadGroup, 4);
            CheckWire("M_3X_T", Blocks.M_3X_T.id, WireBits.TailGroup, 4);
            CheckWire("M_5X", Blocks.M_5X.id, WireBits.IdleGroup, 5);
            CheckWire("M_5X_H", Blocks.M_5X_H.id, WireBits.HeadGroup, 5);
            CheckWire("M_5X_T", Blocks.M_5X_T.id, WireBits.TailGroup, 5);
            CheckWire("M_7X", Blocks.M_7X.id, WireBits.IdleGroup, 6);
            CheckWire("M_7X_H", Blocks.M_7X_H.id, WireBits.HeadGroup, 6);
            CheckWire("M_7X_T", Blocks.M_7X_T.id, WireBits.TailGroup, 6);
            CheckWire("M_11X", Blocks.M_11X.id, WireBits.IdleGroup, 7);
            CheckWire("M_11X_H", Blocks.M_11X_H.id, WireBits.HeadGroup, 7);
            CheckWire("M_11X_T", Blocks.M_11X_T.id, WireBits.TailGroup, 7);
        }

        private static void CheckWire(string name, ushort id, int expectedGroup, int expectedSubtype)
        {
            int seedHighByte = expectedSubtype <= WireBits.CoreSubtype ? 0x8100 : 0x0100;
            ushort expectedId = WireBits.WithState((ushort)(seedHighByte | expectedSubtype), expectedGroup);
            if (id != expectedId)
            {
                UnityEngine.Debug.LogError(
                    $"[WireWorld] Block '{name}' id 0x{id:X4} does not match the wire state encoding " +
                    $"(expected 0x{expectedId:X4}). Generated " +
                    $"BlockDefinitions are likely STALE — run Tools → Titania → Generate Block Definitions " +
                    $"to resync them with BlockDefinitions.csv, otherwise wires (and motors) will not conduct.");
            }
        }

        public void Dispose()
        {
            if (motorEvents.IsCreated)
            {
                motorEvents.Dispose();
            }

            if (noteEvents.IsCreated)
            {
                noteEvents.Dispose();
            }

            chimeAudio.Dispose();
        }
    }
}
