using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using Caelix;

namespace Titania
{
    public class SimpleInfWorldLoader : InfiniteLoader
    {
        // Each pending entry owns a DETACHED region until its job finishes and the entity takes it.
        private HashSet<(JobHandle, VoxelRegion)> allSectorsRemain = new();

        public override void LoadRegion(int3 regionPos)
        {
            if (entity.HasRegion(regionPos))
            {
                return;
            }

            if (regionPos.y < 0)
            {
                return;
            }

            VoxelRegion region = VoxelRegion.Create(regionPos, 1);

            var job = new SimpleWorld.FillRegionJob()
            {
                region = region
            };

            allSectorsRemain.Add((job.Schedule(), region));
            // entity.SetBlock(regionPos * 128 + 64 * Vector3Int.one,
            //     new Block(regionPos.x % 32, regionPos.y % 32, regionPos.z % 32, false));
        }

        public override void Tick()
        {
            base.Tick();

            var copy = allSectorsRemain.ToList();
            foreach (var tuple in copy)
            {
                if (tuple.Item1.IsCompleted)
                {
                    tuple.Item1.Complete();
                    VoxelRegion region = tuple.Item2;
                    MarkRegionLoaded(ref region);
                    allSectorsRemain.Remove(tuple);
                }
            }
        }

        private void OnDestroy()
        {
            foreach (var tuple in allSectorsRemain)
            {
                // Still detached: the entity never took ownership of these.
                VoxelRegion region = tuple.Item2;
                region.Dispose();
            }
        }
        private void OnGUI()
        {
            // Create a rectangle that starts 100px from the left of the screen
            Rect areaRect = new Rect(110, 0, 250, Screen.height);
    
            // Begin the GUI area with the specified rectangle
            GUILayout.BeginArea(areaRect);
            
            GUILayout.BeginVertical(); 

            GUILayout.Box($"Render bounds: {sectorLoadBounds}\n" +
                          $"Render radius: {sectorLoadRadiusInBlocks}\n" +
                          $"Render unload: {sectorUnloadRadiusInBlocks}\n" +
                          $"Sectors generating: {allSectorsRemain.Count}");
            
            GUILayout.EndVertical();
            
            GUILayout.EndArea();
        }
    }
}