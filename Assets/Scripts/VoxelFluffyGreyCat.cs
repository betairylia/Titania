using Unity.Mathematics;
using UnityEngine;
using Voxelis;

namespace Titania
{
    [DefaultExecutionOrder(100)]
    [RequireComponent(typeof(VoxelEntity))]
    public class VoxelFluffyGreyCat : MonoBehaviour
    {
        [SerializeField] private bool generateOnEnable = true;
        [SerializeField] private bool clearExistingBlocksInBounds = true;
        [SerializeField] private Vector3Int origin = Vector3Int.zero;

        [SerializeField] private Block fur = new Block(22, 22, 23, false);
        [SerializeField] private Block lightFur = new Block(27, 27, 28, false);
        [SerializeField] private Block shadowFur = new Block(18, 18, 19, false);
        [SerializeField] private Block eye = Blocks.PC4;
        [SerializeField] private Block pupil = Blocks.CONDUCTOR;
        [SerializeField] private Block nose = Blocks.PC7;
        [SerializeField] private Block whisker = new Block(30, 30, 30, false);

        private VoxelEntity entity;

        private static readonly BoundsInt GenerationBounds = new BoundsInt(
            new Vector3Int(-28, 0, -32),
            new Vector3Int(57, 38, 65));

        private void OnEnable()
        {
            if (generateOnEnable)
            {
                GenerateCat();
            }
        }

        [ContextMenu("Generate Cat")]
        public void GenerateCat()
        {
            entity = GetComponent<VoxelEntity>();

            if (clearExistingBlocksInBounds)
            {
                ClearBounds();
            }

            FillEllipsoid(new int3(0, 14, 4), new float3(13.5f, 9.5f, 18.5f), fur, 0.16f);
            FillEllipsoid(new int3(0, 23, -15), new float3(10.5f, 9.5f, 9.5f), fur, 0.18f);
            FillEllipsoid(new int3(0, 18, -21), new float3(5.5f, 4.5f, 3.5f), lightFur, 0.08f);

            FillLeg(new int3(-8, 5, -8));
            FillLeg(new int3(8, 5, -8));
            FillLeg(new int3(-8, 5, 12));
            FillLeg(new int3(8, 5, 12));

            FillEar(-1);
            FillEar(1);
            FillTail();
            FillFace();
            FillChestFluff();

            entity.RefreshAllocatedBrickLists();
            entity.PropagateDirtyFlags();
        }

        private void ClearBounds()
        {
            foreach (Vector3Int pos in GenerationBounds.allPositionsWithin)
            {
                entity.SetBlock(ToLocal(pos), Block.Empty);
            }
        }

        private void FillLeg(int3 center)
        {
            FillEllipsoid(center, new float3(4.2f, 5.5f, 4.6f), shadowFur, 0.08f);
            FillEllipsoid(center + new int3(0, -3, -1), new float3(5.2f, 2.4f, 5.2f), lightFur, 0.04f);
        }

        private void FillEar(int side)
        {
            int baseX = side * 6;

            for (int y = 26; y <= 36; y++)
            {
                float t = (y - 26) / 10f;
                int halfWidth = Mathf.Max(1, Mathf.RoundToInt(5f * (1f - t)));
                int depth = Mathf.Max(1, Mathf.RoundToInt(4f * (1f - t)));
                int centerX = baseX + Mathf.RoundToInt(side * t * 2f);
                int centerZ = -15 + Mathf.RoundToInt(t * 2f);

                for (int x = centerX - halfWidth; x <= centerX + halfWidth; x++)
                {
                    for (int z = centerZ - depth; z <= centerZ + depth; z++)
                    {
                        float nx = (x - centerX) / (float)(halfWidth + 1);
                        float nz = (z - centerZ) / (float)(depth + 1);
                        if (nx * nx + nz * nz <= 1f)
                        {
                            SetBlock(new int3(x, y, z), fur);
                        }
                    }
                }
            }

            for (int y = 27; y <= 32; y++)
            {
                int innerWidth = 2 + (32 - y) / 2;
                for (int x = baseX - innerWidth; x <= baseX + innerWidth; x++)
                {
                    SetBlock(new int3(x, y, -16), lightFur);
                }
            }
        }

        private void FillTail()
        {
            int3 previous = new int3(10, 16, 21);

            for (int i = 0; i <= 28; i++)
            {
                float t = i / 28f;
                int3 center = new int3(
                    Mathf.RoundToInt(10f + Mathf.Sin(t * Mathf.PI * 1.35f) * 7f),
                    Mathf.RoundToInt(16f + t * 13f),
                    Mathf.RoundToInt(21f + Mathf.Cos(t * Mathf.PI * 1.15f) * 6f));

                DrawLine(previous, center, shadowFur, 2);
                FillEllipsoid(center, new float3(3.6f, 3.2f, 3.6f), shadowFur, 0.04f);
                previous = center;
            }
        }

        private void FillFace()
        {
            SetBlock(new int3(-4, 25, -24), eye);
            SetBlock(new int3(-4, 24, -24), pupil);
            SetBlock(new int3(4, 25, -24), eye);
            SetBlock(new int3(4, 24, -24), pupil);

            FillEllipsoid(new int3(0, 21, -25), new float3(2.1f, 1.5f, 1.2f), nose, 0f);

            DrawLine(new int3(-2, 20, -25), new int3(-11, 22, -29), whisker, 0);
            DrawLine(new int3(-2, 19, -25), new int3(-11, 19, -30), whisker, 0);
            DrawLine(new int3(-2, 18, -24), new int3(-10, 16, -29), whisker, 0);
            DrawLine(new int3(2, 20, -25), new int3(11, 22, -29), whisker, 0);
            DrawLine(new int3(2, 19, -25), new int3(11, 19, -30), whisker, 0);
            DrawLine(new int3(2, 18, -24), new int3(10, 16, -29), whisker, 0);
        }

        private void FillChestFluff()
        {
            for (int y = 10; y <= 21; y++)
            {
                float width = Mathf.Lerp(2f, 7f, (y - 10) / 11f);
                for (int x = -Mathf.CeilToInt(width); x <= Mathf.CeilToInt(width); x++)
                {
                    if (math.abs(x) <= width && Hash(new int3(x, y, -14)) % 3 != 0)
                    {
                        SetBlock(new int3(x, y, -15 - (21 - y) / 4), lightFur);
                    }
                }
            }
        }

        private void FillEllipsoid(int3 center, float3 radius, Block block, float fuzz)
        {
            int3 min = center - new int3(
                Mathf.CeilToInt(radius.x + 2f),
                Mathf.CeilToInt(radius.y + 2f),
                Mathf.CeilToInt(radius.z + 2f));
            int3 max = center + new int3(
                Mathf.CeilToInt(radius.x + 2f),
                Mathf.CeilToInt(radius.y + 2f),
                Mathf.CeilToInt(radius.z + 2f));

            for (int x = min.x; x <= max.x; x++)
            {
                for (int y = min.y; y <= max.y; y++)
                {
                    for (int z = min.z; z <= max.z; z++)
                    {
                        int3 pos = new int3(x, y, z);
                        float3 delta = (new float3(pos - center)) / radius;
                        float d = math.lengthsq(delta);

                        if (d <= 1f)
                        {
                            SetBlock(pos, ChooseFurBlock(pos, d, block));
                        }
                        else if (fuzz > 0f && d <= 1f + fuzz && Hash(pos) % 5 == 0)
                        {
                            SetBlock(pos, lightFur);
                        }
                    }
                }
            }
        }

        private Block ChooseFurBlock(int3 pos, float ellipsoidDistance, Block baseBlock)
        {
            if (ellipsoidDistance > 0.82f && Hash(pos) % 7 == 0)
            {
                return lightFur;
            }

            if (ellipsoidDistance > 0.72f && Hash(pos) % 11 == 0)
            {
                return shadowFur;
            }

            return baseBlock;
        }

        private void DrawLine(int3 start, int3 end, Block block, int radius)
        {
            int3 delta = end - start;
            int steps = math.max(math.max(math.abs(delta.x), math.abs(delta.y)), math.abs(delta.z));

            for (int i = 0; i <= steps; i++)
            {
                float t = steps == 0 ? 0f : i / (float)steps;
                int3 pos = new int3(
                    Mathf.RoundToInt(Mathf.Lerp(start.x, end.x, t)),
                    Mathf.RoundToInt(Mathf.Lerp(start.y, end.y, t)),
                    Mathf.RoundToInt(Mathf.Lerp(start.z, end.z, t)));

                if (radius <= 0)
                {
                    SetBlock(pos, block);
                    continue;
                }

                FillEllipsoid(pos, new float3(radius, radius, radius), block, 0f);
            }
        }

        private void SetBlock(int3 localPos, Block block)
        {
            entity.SetBlock(ToLocal(localPos), block);
        }

        private int3 ToLocal(Vector3Int localPos)
        {
            return ToLocal(new int3(localPos.x, localPos.y, localPos.z));
        }

        private int3 ToLocal(int3 localPos)
        {
            return localPos + new int3(origin.x, origin.y, origin.z);
        }

        private static uint Hash(int3 pos)
        {
            unchecked
            {
                uint h = 2166136261u;
                h = (h ^ (uint)pos.x) * 16777619u;
                h = (h ^ (uint)pos.y) * 16777619u;
                h = (h ^ (uint)pos.z) * 16777619u;
                return h;
            }
        }
    }
}
