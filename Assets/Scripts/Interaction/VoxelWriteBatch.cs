using System;
using Unity.Mathematics;

namespace Titania.Interaction
{
    /// <summary>
    /// One batch of voxel writes, reused between operations. The whole batch goes out as a
    /// single WriteVoxelsCommand, so a shaped stamp is one message rather than one per voxel.
    /// </summary>
    public sealed class VoxelWriteBatch
    {
        private VoxelRecord[] records = new VoxelRecord[256];
        private int count;

        /// <summary>Records added since the last <see cref="Clear"/>.</summary>
        public int Count => count;

        /// <summary>Drops every record. The backing array is kept for the next batch.</summary>
        public void Clear()
        {
            count = 0;
        }

        /// <summary>Appends one voxel write, growing the buffer when it is full.</summary>
        public void Add(int3 position, ushort block, short meta)
        {
            if (count == records.Length)
            {
                Array.Resize(ref records, records.Length * 2);
            }

            records[count++] = new VoxelRecord { Position = position, Block = block, Meta = meta };
        }

        /// <summary>The batch as it stands, ready to send. Valid until the next mutation.</summary>
        public ReadOnlySpan<VoxelRecord> Records => new(records, 0, count);
    }
}
