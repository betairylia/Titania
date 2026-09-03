using System.Collections.Generic;
using Dynamics;
using Titania;
using Unity.Mathematics;
using UnityEngine;
using Caelix;
using Caelix.Client;
using Caelix.Utils;

namespace Titania.Interaction
{
    /// <summary>
    /// The default tool: break with the left button, place the block in hand with the right, pick
    /// with the middle. Alt and Ctrl on the wheel resize and reshape the stamp, so one click can
    /// affect a whole disc, box or drill rather than a single voxel.
    /// </summary>
    [CreateAssetMenu(menuName = "Titania/Interaction Tools/Break Place", fileName = "BreakPlace")]
    public sealed class BreakPlaceTool : InteractionTool
    {
        private static readonly Color BreakColor = new(1.0f, 0.40f, 0.26f, 0.85f);
        private static readonly Color PlaceColor = new(0.40f, 0.95f, 0.62f, 0.75f);

        // The voxels the current stamp covers, regenerated per operation and per preview rebuild.
        private List<int3> shapeCells;
        private VoxelWriteBatch batch;

        protected override void OnBound()
        {
            shapeCells = new List<int3>();
            batch = new VoxelWriteBatch();
            CursorShape.Changed += OnCursorShapeChanged;
        }

        protected override void OnUnbound()
        {
            CursorShape.Changed -= OnCursorShapeChanged;
        }

        public override void OnTick(bool selected, bool inputLive)
        {
            if (selected && inputLive)
            {
                HandleCursorShapeInput();
            }
        }

        public override void OnLeftClick()
        {
            EntityView hitView = Context.HitView;
            CaelixClient client = Context.Client;
            if (hitView == null || client == null)
            {
                return;
            }

            Block removedBlock = hitView.Data.GetBlock(Context.Hit);
            GenerateStamp(placing: false);

            batch.Clear();
            foreach (int3 cell in shapeCells)
            {
                if (hitView.Data.GetBlock(cell).isEmpty)
                {
                    continue; // nothing there — skip so the count reports real work
                }

                batch.Add(cell, 0, 0);
            }

            int removed = batch.Count;
            if (removed > 0)
            {
                client.WriteVoxels(
                    Context.HitTarget.PersistentGuid, batch.Records, WriteVoxelsFlags.None, Context.WorldId);
            }

            Context.Announce(removed == 1
                ? $"Broke {FormatBlock(removedBlock.data)}"
                : $"Broke {removed} voxels");
        }

        public override void OnRightClick()
        {
            EntityView hitView = Context.HitView;
            CaelixClient client = Context.Client;
            if (hitView == null || client == null)
            {
                return;
            }

            bool detached = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);

            ushort handblock = Context.HandBlock;
            Block block = new Block(handblock);
            GenerateStamp(placing: true);

            if (detached)
            {
                // Built from the free cells only, exactly like an attached place. A detached body
                // spawned overlapping solid voxels would be shoved out by the solver on the next tick.
                int3 anchor = Context.Hit + Context.HitNormal;

                batch.Clear();
                foreach (int3 cell in shapeCells)
                {
                    if (!hitView.Data.GetBlock(cell).isEmpty)
                    {
                        continue;
                    }

                    batch.Add(DetachedEntities.BlockPosition + (cell - anchor), handblock, NewBlockMeta().data);
                }

                int detachedCount = batch.Count;
                if (detachedCount > 0)
                {
                    Guid128 guid = Context.NewGuid();
                    Context.SpawnEntity(
                        guid, DetachedEntities.Pose(hitView, anchor), isStatic: true, "Detached Voxel Block");
                    client.WriteVoxels(guid, batch.Records, WriteVoxelsFlags.WriteMeta, Context.WorldId);
                }

                Context.Announce(detachedCount switch
                {
                    0 => "No free space",
                    1 => $"Placed {FormatBlock(block.data)} (detached)",
                    _ => $"Placed {detachedCount} voxels (detached)"
                });
                return;
            }

            batch.Clear();
            foreach (int3 cell in shapeCells)
            {
                if (!hitView.Data.GetBlock(cell).isEmpty)
                {
                    continue; // never overwrite existing voxels — the preview shows the same rule
                }

                batch.Add(cell, handblock, NewBlockMeta().data);
            }

            int placed = batch.Count;
            if (placed > 0)
            {
                client.WriteVoxels(
                    Context.HitTarget.PersistentGuid,
                    batch.Records,
                    WriteVoxelsFlags.OnlyEmpty | WriteVoxelsFlags.WriteMeta,
                    Context.WorldId);
            }

            Context.Announce(placed == 1
                ? $"Placed {FormatBlock(block.data)}"
                : $"Placed {placed} voxels");
        }

        /// <summary>
        /// Break cells (warm) and place cells (green) at once. They can never overlap: a break cell
        /// must hold a block and a place cell must be empty, so the two sets are disjoint and the
        /// shapes stay readable — a Line drills one way and builds the other.
        ///
        /// At size 1 the two would be a red cube stuck to a green cube on every surface, which is
        /// noise rather than information. That case collapses to one neutral marker on the pointed
        /// voxel; left breaks it, right places on the face you can already see.
        /// </summary>
        public override bool BuildCursorPreview(VoxelCursorPreview preview)
        {
            var key = new CursorPreviewKey(
                Context.HitTarget.GetEntityId(),
                Context.Hit,
                Context.HitNormal,
                0,
                CursorShape.Kind,
                CursorShape.Size,
                0);

            if (!preview.BeginIfChanged(key))
            {
                return true;
            }

            if (CursorShape.IsSingleVoxel)
            {
                preview.Add(Context.Hit, TargetColor);
                preview.Build();
                return true;
            }

            EntityView hitView = Context.HitView;

            GenerateStamp(placing: false);
            foreach (int3 cell in shapeCells)
            {
                if (!hitView.Data.GetBlock(cell).isEmpty)
                {
                    preview.Add(cell, BreakColor);
                }
            }

            GenerateStamp(placing: true);
            foreach (int3 cell in shapeCells)
            {
                if (hitView.Data.GetBlock(cell).isEmpty)
                {
                    preview.Add(cell, PlaceColor);
                }
            }

            preview.Build();
            return true;
        }

        private void OnCursorShapeChanged()
        {
            Context.InvalidateCursorPreview();
            Context.Announce(CursorShape.Describe());
        }

        /// <summary>
        /// Alt + wheel resizes the cursor, Ctrl + wheel cycles the shape. Both modifiers suppress
        /// the hand palette's own wheel handling, so one notch never does two things at once.
        /// </summary>
        private void HandleCursorShapeInput()
        {
            float scroll = Input.mouseScrollDelta.y;
            if (Mathf.Abs(scroll) < 0.01f)
            {
                return;
            }

            int steps = scroll > 0.0f ? 1 : -1;

            if (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt))
            {
                CursorShape.Resize(steps);
            }
            else if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
            {
                CursorShape.CycleKind(steps);
            }
        }

        /// <summary>
        /// Fills <see cref="shapeCells"/> with the voxels the stamp covers. A break stamp is
        /// anchored on the pointed voxel and runs into the surface; a place stamp is anchored on the
        /// face in front of it and runs out of it. At size 1 this is the classic single-block cursor.
        /// </summary>
        private void GenerateStamp(bool placing)
        {
            int3 hitNormal = Context.HitNormal;
            int3 origin = placing ? Context.Hit + hitNormal : Context.Hit;
            CursorShape.Generate(shapeCells, origin, hitNormal, intoSurface: !placing);
        }

        /// <summary>
        /// Fresh per-voxel metadata for the block currently in hand. Grass and PLANT (fern seed)
        /// carry per-voxel CA state; everything else is placed cleared. Both randomised seeds are
        /// drawn per voxel, so a shaped stamp of grass varies across its own footprint.
        /// </summary>
        private Meta NewBlockMeta()
        {
            ushort handblock = Context.HandBlock;

            if (handblock == Blocks.GRASS.id)
            {
                return RandomGrassMeta();
            }

            if (handblock == Blocks.PLANT.id)
            {
                return RandomFernSeedMeta();
            }

            return new Meta { data = 0 };
        }

        // Fresh grass state for the Plants CA: random GrowthPotential 2..7 and GrowthDirection 1..9,
        // GrowFlower = 0, Growth = 0. Both are non-zero, so an initialised grass never reads as blank.
        private static Meta RandomGrassMeta()
        {
            int potential = UnityEngine.Random.Range(2, 8); // 2..7 inclusive
            int dir = UnityEngine.Random.Range(1, 10);      // 1..9 inclusive
            return new Meta { data = GrassMeta.Encode(potential, dir, false, false) };
        }

        // Fresh fern seed for the FernWorld CA: a stem tip with random height 7..11 and a random 3-bit
        // genome (seeds the per-node frond subset and length jitter). The fern then grows itself over ticks.
        private static Meta RandomFernSeedMeta()
        {
            int height = UnityEngine.Random.Range(7, 12); // 7..11 inclusive
            int genome = UnityEngine.Random.Range(0, 8);  // 0..7
            return new Meta { data = FernMeta.EncodeStemTip(height, 0, genome) };
        }

        private void Reset()
        {
            SetPresentationDefaults(
                "Break / Place",
                "Break-Place",
                "TAB\nLMB\nRMB\nSHIFT + RMB\nMMB\nALT / CTRL + WHEEL",
                "NEXT TOOL\nBREAK\nPLACE\nPLACE (DETACHED)\nPICK\nSIZE / SHAPE");
        }
    }
}
