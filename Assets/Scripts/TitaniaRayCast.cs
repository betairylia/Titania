using Unity.Mathematics;
using UnityEngine;
using Voxelis;
using VoxelisX;

namespace DefaultNamespace
{
    public class TitaniaRayCast : VoxelRayCast
    {
        protected override void HandleLeftClick()
        {
            hitTarget.SetBlock(hit, Block.Empty);
        }

        protected override void HandleRightClick()
        {
            int3 placePosition = hit + hitNormal;
            hitTarget.SetBlock(placePosition, new Block(handblock));
            hitTarget.SetMeta(placePosition, new Meta{ data = 0x1532 });
        }

        protected override void HandleMiddleClick()
        {
            Block block = hitTarget.GetBlock(hit);
            handblock = block.data;
            Debug.Log($"Picked block: {block.data} | meta: {hitTarget.GetMeta(hit).data}");
        }
    }
}