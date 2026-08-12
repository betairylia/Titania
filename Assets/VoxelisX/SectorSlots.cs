using System;
using System.Runtime.CompilerServices;
using Unity.Mathematics;
using Voxelis;

namespace VoxelisX
{
    public struct Meta : IEquatable<Meta>
    {
        public short data;

        public bool Equals(Meta other)
        {
            return data == other.data;
        }

        public override bool Equals(object obj)
        {
            return obj is Meta other && Equals(other);
        }

        public override int GetHashCode()
        {
            return data.GetHashCode();
        }
    }
    
    public static class SectorSlots
    {
        public enum TitaniaSectorSlots
        {
            Block = 0,
            PhysicsInfo = 1,
            Meta = 2,
        }
        
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void SetMeta(ref this Sector sector, int x, int y, int z, Meta meta)
        {
            sector.SetVoxelSlot((SectorSlotId)TitaniaSectorSlots.Meta, x, y, z, meta);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Meta GetMeta(ref this Sector sector, int x, int y, int z)
        {
            return sector.GetVoxelSlot<Meta>((SectorSlotId)TitaniaSectorSlots.Meta, x, y, z);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void SetMeta(this VoxelEntity entity, int3 pos, Meta meta)
        {
            entity.SetSlot<Meta>((SectorSlotId)TitaniaSectorSlots.Meta, pos, meta);
        }
        
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Meta GetMeta(this VoxelEntity entity, int3 pos)
        {
            return entity.GetSlot<Meta>((SectorSlotId)TitaniaSectorSlots.Meta, pos);
        }
    }
}