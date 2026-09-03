using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using Caelix;
using Caelix.Client;
using Caelix.Net;
using Caelix.Simulation;
using Caelix.Utils;
using Dynamics;

namespace Titania.Interaction
{
    /// <summary>
    /// One voxel on the wire: an entity-local position (or an offset from an anchor), its block,
    /// and its Titania Meta value. Sixteen bytes, used as the payload record of
    /// <see cref="WriteVoxelsCommand"/> and <see cref="EntityVoxelsReply"/>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VoxelRecord
    {
        public int3 Position;
        public ushort Block;
        public short Meta;
    }

    [Flags]
    public enum WriteVoxelsFlags : byte
    {
        None = 0,

        /// <summary>Skip records whose target voxel is not empty.</summary>
        OnlyEmpty = 1,

        /// <summary>Refuse the whole command when any target voxel is not empty.</summary>
        AllOrNothing = 2,

        /// <summary>Write the Meta slot as well as the Block slot.</summary>
        WriteMeta = 4,
    }

    /// <summary>
    /// Client request: write a batch of voxels into one entity. Followed by
    /// <see cref="Count"/> <see cref="VoxelRecord"/>s as the trailing payload.
    /// </summary>
    public struct WriteVoxelsCommand
    {
        public Guid128 Entity;
        public uint Count;
        public WriteVoxelsFlags Flags;
    }

    /// <summary>Client query: every solid voxel of an entity, with its Meta, relative to an anchor.</summary>
    public struct EntityVoxelsQuery
    {
        public Guid128 Entity;
        public int3 Anchor;
        public uint MaxCount;
    }

    /// <summary>
    /// Reply to <see cref="EntityVoxelsQuery"/>. Followed by <see cref="Count"/>
    /// <see cref="VoxelRecord"/>s whose positions are offsets from the anchor.
    /// <see cref="Complete"/> is zero when the entity is missing or larger than the request allowed;
    /// the payload is then empty.
    /// </summary>
    public struct EntityVoxelsReply
    {
        public Guid128 Entity;
        public int3 Anchor;
        public uint Count;
        public byte Complete;
    }

    /// <summary>
    /// Titania's own command, query, and event types, registered after the engine types on both
    /// ends. This is the reference for adding game-defined messages to Caelix.
    /// </summary>
    public static class TitaniaNetTypes
    {
        /// <summary>Upper bound on records per command or reply. Matches the clipboard limit.</summary>
        public const int MaxVoxelRecords = 65536;

        private static readonly SectorSlotId MetaSlot = (SectorSlotId)SectorSlots.TitaniaSectorSlots.Meta;

        // Servers whose handlers are already installed. A weak table so a host destroyed between
        // play sessions does not keep its server alive.
        private static readonly ConditionalWeakTable<CaelixServer, object> registeredServers = new();

        private static readonly List<int3> positionScratch = new();

        /// <summary>Game types, registered after the engine types in a fixed order on both ends.</summary>
        public static void RegisterAll(NetTypeRegistry registry)
        {
            registry.Register<ChimeNoteEvent>();
            registry.Register<WriteVoxelsCommand>();
            registry.Register<EntityVoxelsQuery>();
            registry.Register<EntityVoxelsReply>();
        }

        /// <summary>Installs the server-side handlers for Titania's commands and queries.</summary>
        public static void RegisterServerHandlers(CaelixServer server)
        {
            server.RegisterCommand<WriteVoxelsCommand>(
                (ServerConnection connection, CaelixWorld world, in WriteVoxelsCommand cmd, ref NetMessageReader payload) =>
                {
                    if (!world.TryGetEntity(cmd.Entity, out VoxelEntityData data))
                    {
                        return;
                    }

                    int size = UnsafeUtility.SizeOf<VoxelRecord>();
                    if (cmd.Count > MaxVoxelRecords || payload.Remaining < cmd.Count * size)
                    {
                        return;
                    }

                    // Sector storage inside the record is shared, so writing through this copy is
                    // the same write as world.SetBlock; there is nothing to copy back.
                    ReadOnlySpan<VoxelRecord> records =
                        MemoryMarshal.Cast<byte, VoxelRecord>(payload.ReadSpan((int)cmd.Count * size));

                    if ((cmd.Flags & WriteVoxelsFlags.AllOrNothing) != 0)
                    {
                        for (int i = 0; i < records.Length; i++)
                        {
                            if (!data.GetBlock(records[i].Position).isEmpty)
                            {
                                return;
                            }
                        }
                    }

                    bool onlyEmpty = (cmd.Flags & WriteVoxelsFlags.OnlyEmpty) != 0;
                    bool writeMeta = (cmd.Flags & WriteVoxelsFlags.WriteMeta) != 0;

                    for (int i = 0; i < records.Length; i++)
                    {
                        int3 position = records[i].Position;
                        if (onlyEmpty && !data.GetBlock(position).isEmpty)
                        {
                            continue;
                        }

                        data.SetBlock(position, new Block(records[i].Block));
                        if (writeMeta)
                        {
                            data.SetSlot(MetaSlot, position, new Meta { data = records[i].Meta });
                        }
                    }
                });

            server.RegisterQuery<EntityVoxelsQuery, EntityVoxelsReply>(
                (ServerConnection connection, CaelixWorld world, in EntityVoxelsQuery query,
                    ref NetMessageReader requestPayload, NetMessageWriter replyPayload) =>
                {
                    var reply = new EntityVoxelsReply { Entity = query.Entity, Anchor = query.Anchor };
                    if (!world.TryGetEntity(query.Entity, out VoxelEntityData data))
                    {
                        return reply;
                    }

                    int max = (int)math.min(query.MaxCount, (uint)MaxVoxelRecords);
                    positionScratch.Clear();
                    bool complete = data.CollectSolidVoxelPositions(positionScratch, max + 1);
                    if (!complete || positionScratch.Count > max)
                    {
                        return reply; // larger than the request allowed; Complete stays zero
                    }

                    for (int i = 0; i < positionScratch.Count; i++)
                    {
                        int3 position = positionScratch[i];
                        replyPayload.Write(new VoxelRecord
                        {
                            Position = position - query.Anchor,
                            Block = data.GetBlock(position).data,
                            Meta = data.GetSlot<Meta>(MetaSlot, position).data,
                        });
                    }

                    reply.Count = (uint)positionScratch.Count;
                    reply.Complete = 1;
                    return reply;
                });
        }

        /// <summary>
        /// Idempotent. In Host role server and client share one registry; both calls are kept so the
        /// shape matches a remote client.
        /// </summary>
        public static void EnsureRegistered(CaelixHost host)
        {
            if (host == null)
            {
                return;
            }

            host.EnsureInitialized();
            if (host.Server == null || host.Client == null)
            {
                return;
            }

            if (!registeredServers.TryGetValue(host.Server, out _))
            {
                registeredServers.Add(host.Server, new object());
                RegisterAll(host.Server.Types);
                RegisterServerHandlers(host.Server);
            }

            RegisterAll(host.Client.Types);
        }

        #region Client helpers

        /// <summary>
        /// Writes a batch of voxels into one entity. Silently ignored for an empty batch or one
        /// larger than <see cref="MaxVoxelRecords"/>.
        /// </summary>
        public static void WriteVoxels(
            this CaelixClient client,
            Guid128 entity,
            ReadOnlySpan<VoxelRecord> records,
            WriteVoxelsFlags flags,
            ushort worldId = 0)
        {
            if (records.Length == 0 || records.Length > MaxVoxelRecords)
            {
                return;
            }

            client.SendCommand(
                new WriteVoxelsCommand
                {
                    Entity = entity,
                    Count = (uint)records.Length,
                    Flags = flags,
                },
                MemoryMarshal.AsBytes(records),
                worldId);
        }

        /// <summary>
        /// Asks the server for every solid voxel of an entity, with its Meta, as offsets from
        /// <paramref name="anchor"/>. The callback runs when the reply arrives.
        /// </summary>
        public static void QueryEntityVoxels(
            this CaelixClient client,
            Guid128 entity,
            int3 anchor,
            int maxCount,
            Action<EntityVoxelsReply, VoxelRecord[]> onReply,
            ushort worldId = 0)
        {
            client.SendQuery<EntityVoxelsQuery, EntityVoxelsReply>(
                new EntityVoxelsQuery
                {
                    Entity = entity,
                    Anchor = anchor,
                    MaxCount = (uint)math.max(0, maxCount),
                },
                ReadOnlySpan<byte>.Empty,
                (ushort replyWorldId, in EntityVoxelsReply reply, ref NetMessageReader payload) =>
                {
                    int size = UnsafeUtility.SizeOf<VoxelRecord>();
                    VoxelRecord[] records = reply.Count == 0
                        ? Array.Empty<VoxelRecord>()
                        : MemoryMarshal.Cast<byte, VoxelRecord>(payload.ReadSpan((int)reply.Count * size)).ToArray();
                    onReply?.Invoke(reply, records);
                },
                worldId);
        }

        #endregion
    }
}
