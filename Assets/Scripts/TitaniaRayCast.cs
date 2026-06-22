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
            Block block = new Block(handblock);
            Meta meta = new Meta { data = 0x1532 };

            if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
            {
                VoxelEntity detachedEntity = CreateAlignedDetachedEntity(placePosition);
                detachedEntity.SetBlock(int3.zero, block);
                detachedEntity.SetMeta(int3.zero, meta);
                return;
            }

            hitTarget.SetBlock(placePosition, block);
            hitTarget.SetMeta(placePosition, meta);
        }

        private VoxelEntity CreateAlignedDetachedEntity(int3 targetBlockPosition)
        {
            Transform targetTransform = hitTarget.transform;
            GameObject obj = new GameObject("Detached Voxel Block");
            obj.SetActive(false);
            Transform objTransform = obj.transform;

            objTransform.SetParent(targetTransform.parent, false);
            objTransform.localRotation = targetTransform.localRotation;
            objTransform.localScale = targetTransform.localScale;
            objTransform.position = targetTransform.TransformPoint(new Vector3(
                targetBlockPosition.x,
                targetBlockPosition.y,
                targetBlockPosition.z));

            var entity = obj.AddComponent<VoxelEntity>();
            obj.AddComponent<VoxelBody>();
            obj.SetActive(true);
            return entity;
        }

        protected override void HandleMiddleClick()
        {
            Block block = hitTarget.GetBlock(hit);
            handblock = block.data;
            Debug.Log($"Picked block: {block.data} | meta: {hitTarget.GetMeta(hit).data}");
        }
    }
}
