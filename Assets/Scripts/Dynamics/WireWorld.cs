using System;
using Titania;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Voxelis;
using Voxelis.Tick;
using Voxelis.Utils;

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
    /// State TRANSITIONS, by contrast, are only defined for subtypes whose id keeps a single high
    /// byte across idle/head/tail (conductor and motor today) — see <see cref="IsConductingSubtype"/>.
    /// Other subtypes are left untouched so their non-uniform ids are never corrupted by naive bit math.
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

        // Plain static helpers: Burst inlines them into the job's compiled call tree.
        public static bool IsHead(ushort id) => (id & GroupMask) == HeadGroup;

        public static bool IsTail(ushort id) => (id & GroupMask) == TailGroup;

        public static bool IsIdle(ushort id) => (id & GroupMask) == IdleGroup;

        public static int Subtype(ushort id) => id & SubtypeMask;

        /// <summary>
        /// Subtypes whose idle/head/tail ids share one high byte, so the state can advance by
        /// swapping the low-byte group. Only these run the CA; everything else stays inert.
        /// Conductor (0) and motor (1) qualify today; rootstone/chimes are left for a later pass
        /// that will supply their (non-uniform) per-state ids explicitly.
        /// </summary>
        public static bool IsConductingSubtype(int subtype)
            => subtype == ConductorSubtype || subtype == MotorSubtype;

        /// <summary>Rebuilds an id in the given state group, preserving the block's high byte and subtype.</summary>
        public static ushort WithGroup(ushort id, int group)
            => (ushort)((id & HighByteMask) | group | (id & SubtypeMask));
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

    /// <summary>
    /// Legacy placeholder automata extracted from WireWorld.
    /// Kept for experimentation and regression checks.
    /// </summary>
    [BurstCompile]
    public struct LegacyNeighborhoodSolidCountJob : IJobParallelForDefer
    {
        public NativeArray<VoxelisXWorld.BrickInfo> brickInfos;

        public void Execute(int index)
        {
            VoxelisXWorld.BrickInfo brickInfo = brickInfos[index];
            SectorHandle workingSector = brickInfo.Sector;

            SectorNeighborhoodReaderHelper readerHelper =
                new SectorNeighborhoodReaderHelper(
                    brickInfo.Sector,
                    brickInfo.Neighbors
                );

            for (int x = 0; x < 8; x++)
            {
                for (int y = 0; y < 8; y++)
                {
                    for (int z = 0; z < 8; z++)
                    {
                        int3 blockPos = brickInfo.BrickOrigin + new int3(x, y, z);

                        byte solid = 0;
                        foreach (var d in NeighborhoodSettings.Directions)
                        {
                            solid += (byte)((readerHelper.GetBlock(blockPos + d).id > 0) ? 1 : 0);
                        }

                        workingSector.SetBlock(
                            blockPos.x,
                            blockPos.y,
                            blockPos.z,
                            (solid == 4) ? new Block(15, 15, 15, false) : default
                        );
                    }
                }
            }
        }
    }

    [BurstCompile]
    public struct WireWorldJob : IJobParallelForDefer
    {
        public NativeArray<VoxelisXWorld.BrickInfo> brickInfos;
        [ReadOnly] public AutomataReadContext ctx;

        /// <summary>Motor thrusts produced this tick; drained next tick into the force command stream.</summary>
        public NativeQueue<MotorEvent>.ParallelWriter motorEvents;

        public void Execute(int index)
        {
            VoxelisXWorld.BrickInfo brickInfo = brickInfos[index];
            SectorHandle workingSector = brickInfo.Sector;

            VoxelNeighborhoodReader reader = ctx.CreateReader(brickInfo);

            for (int x = 0; x < 8; x++)
            {
                for (int y = 0; y < 8; y++)
                {
                    for (int z = 0; z < 8; z++)
                    {
                        int3 blockPos = brickInfo.BrickOrigin + new int3(x, y, z);
                        ushort currentId = reader.GetLocalBlock(blockPos).id;

                        ushort nextId = NextState(currentId, blockPos, ref reader,
                            out bool motorFired, out int3 motorDirLocal);

                        workingSector.SetBlock(blockPos.x, blockPos.y, blockPos.z, new Block(nextId));

                        if (motorFired)
                        {
                            EmitMotorThrust(brickInfo, blockPos, motorDirLocal);
                        }
                    }
                }
            }
        }

        private void EmitMotorThrust(VoxelisXWorld.BrickInfo brickInfo, int3 sectorLocalVoxel, int3 dirLocal)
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
        /// Advances one cell. For conductor/motor cells this is the classic WireWorld rule
        /// (head→tail→idle, idle→head when 1 or 2 neighbours are heads). When a MOTOR cell energizes
        /// it reports the rising edge plus the summed current-flow direction so the caller can thrust.
        /// Air and non-conducting wire subtypes (rootstone/chimes) are returned unchanged.
        /// </summary>
        private static ushort NextState(
            ushort currentId,
            int3 blockPos,
            ref VoxelNeighborhoodReader reader,
            out bool motorFired,
            out int3 motorDirLocal)
        {
            motorFired = false;
            motorDirLocal = int3.zero;

            if (currentId == 0)
            {
                return 0; // air
            }

            if (WireBits.IsHead(currentId))
            {
                int subtype = WireBits.Subtype(currentId);
                return WireBits.IsConductingSubtype(subtype)
                    ? WireBits.WithGroup(currentId, WireBits.TailGroup)
                    : currentId;
            }

            if (WireBits.IsTail(currentId))
            {
                int subtype = WireBits.Subtype(currentId);
                return WireBits.IsConductingSubtype(subtype)
                    ? WireBits.WithGroup(currentId, WireBits.IdleGroup)
                    : currentId;
            }

            if (WireBits.IsIdle(currentId))
            {
                int subtype = WireBits.Subtype(currentId);
                if (!WireBits.IsConductingSubtype(subtype))
                {
                    return currentId; // inert placed idle variant (rootstone/chime)
                }

                // Count head neighbours (any wire subtype counts as a source) and accumulate the
                // current-flow direction = sum of (motorPos - sourcePos) over those sources.
                int headCount = 0;
                int3 dirSum = int3.zero;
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
                            if (WireBits.IsHead(reader.GetBlock(blockPos + d).id))
                            {
                                headCount++;
                                dirSum -= d; // motorPos - neighborPos = -d, points along current flow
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

                return WireBits.WithGroup(currentId, WireBits.HeadGroup);
            }

            return currentId; // not a wire block — leave as-is
        }
    }

    public class WireWorld : ITickHook<VoxelisXWorld.AutomataStageInputs>, IDisposable
    {
        private readonly VoxelisXWorld world;
        private NativeQueue<MotorEvent> motorEvents;

        /// <summary>Per-rising-edge impulse magnitude for motor wires; live-tunable from TitaniaCore.</summary>
        public float MotorImpulse;

        /// <summary>Logs, per tick, how many motor thrusts fired and why any were dropped.</summary>
        public bool DebugMotor;

        public WireWorld(VoxelisXWorld world, float motorImpulse)
        {
            this.world = world;
            MotorImpulse = motorImpulse;
            motorEvents = new NativeQueue<MotorEvent>(Allocator.Persistent);
            ValidateWireEncoding();
        }

        public bool Execute(VoxelisXWorld.AutomataStageInputs inputs, JobHandle stageStart, JobHandle chained,
            out JobHandle handle)
        {
            // Drain the PREVIOUS tick's motor thrusts (that job has long completed) into the world's
            // force command stream, which applies them pre-step THIS tick. Net effect: motor thrust
            // lands one tick (~1/TPS) after the rising edge — imperceptible, and it keeps the whole
            // thing on the existing force pipeline with no engine changes and no capacity guessing.
            DrainMotorEvents();

            var job = new WireWorldJob
            {
                brickInfos = inputs.BricksRequiredUpdate.AsDeferredJobArray(),
                ctx = inputs.ReadContext,
                motorEvents = motorEvents.AsParallelWriter()
            };
            handle = job.Schedule(inputs.BricksRequiredUpdate, 32, chained);

            return true;
        }

        private void DrainMotorEvents()
        {
            if (!motorEvents.IsCreated)
            {
                return;
            }

            VoxelBodyForceCommandStream forces = world != null ? world.BodyForceCommands : null;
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
                && world.bodies != null
                && world.bodies.TryGetValue(entityId, out VoxelBody body)
                && body != null
                && body.enabled
                && !body.isStatic;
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
        }

        private static void CheckWire(string name, ushort id, int expectedGroup, int expectedSubtype)
        {
            if ((id & WireBits.GroupMask) != expectedGroup || (id & WireBits.SubtypeMask) != expectedSubtype)
            {
                UnityEngine.Debug.LogError(
                    $"[WireWorld] Block '{name}' id 0x{id:X4} does not match the wire state encoding " +
                    $"(expected low-byte group 0x{expectedGroup:X2}, subtype {expectedSubtype}). Generated " +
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
        }
    }
}
