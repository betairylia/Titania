# Voxel storage abstraction proposal

Date: 2026-09-09. Status: proposed design; none of the new APIs below are implemented.

Keep coordinate reads, bulk brick access, and one reusable automata work list. Hide
the spatial index and allocator. Initially retain sector indexing and replace
sector-wide slot payloads with independent pooled brick-slot records.

First establish the [benchmark baseline](voxel-benchmark-suite-proposal.md).
Pseudocode below describes contracts, not compilable C#.

## Shared public data API

Rendering and replica reception are client-specific systems, but voxel-reading
code can use the same API on either side. The owning world binds the source once.
Changing the bound source also changes its lifecycle and change subscription.

```csharp
struct VoxelEntityData
{
    EntityId Id;
    RigidTransform Transform;
    private StoreHandle storage; // Copies share storage; world owns disposal.
}

data.GetSlot<Block>(BlockSlot, position); // One coordinate lookup.

using var brick = data.OpenBrick(key);   // Bind once for many accesses.
var blocks = brick.ReadSlot<Block>(BlockSlot);
Process(blocks);                         // Direct span-based inner loop.
```

- Coordinates are entity-local; entities retain rigid transforms and unit scale.
- `GetSlot` returns a declared default for a missing slot in known resident data.
- `TryGetSlot` distinguishes available, not resident, and not replicated.
- Source-independent reads do not imply identical data availability or write authority.
- A bulk view pins/borrows a committed revision for its scope. Allocation,
  replacement, and disposal cannot invalidate outstanding readers.
- Raw spans and pointers are temporary access mechanisms, not persistent IDs.

## First backend: sector index and sparse slot payloads

```csharp
struct VoxelStore
{
    SpatialIndex index;             // Initially SectorIndex.
                                   // Future: FlatBrickIndex, TreeIndex.
    SlabPool<BrickRecord> bricks;
    SlotPool pools[slot, layout];
    PendingEdits pending;
}

struct SectorIndex
{
    HashMap<int3, SectorPageHandle> pages;
}

struct SectorPage
{
    BrickRef bricks[16 * 16 * 16];  // 0 = unallocated coordinate.
    BitSet allocated;
    RequiredFlags required[16 * 16 * 16];
    // An unallocated position can still require automata work.
}

struct BrickRecord
{
    PoolRef values[16];             // 0 = slot default; independent allocation.
    AuxRef derived;                // Optional occupancy / physics summaries.
    SlotMask changedSlots;
    DirtyFlags dirty;
    DirectionMask changedBoundary;
}

struct PoolRef { uint value; }      // Resolve when binding a brick-slot.

struct SlotPool
{
    StableSlabs storage;            // Existing payloads stay put during jobs.
    // Record bytes = product(SampleCount) * sizeof(slot type).
}

struct BrickLayout
{
    int3 SampleCount;               // Initially (8, 8, 8).
    int SampleStep;                 // 1 for exact simulation; larger for LOD.
}
```

```text
Brick A: [Block -> record 10] [Meta -> record 27] [Temperature -> null]
Brick B: [Block -> record 11] [Meta -> null]      [Temperature -> record 4]
```

Allocate brick headers in slabs, not a separate heap buffer per brick. Sixteen
32-bit slot references cost 64 bytes per brick; sixteen 64-bit pointers cost
128 bytes. These exclude other header fields, aux data, spare capacity, and
pending edits. Reference resolution occurs once per bound slot, not per voxel.
Pool allocation still needs synchronization or worker-local caches. Preserve
spatial locality within slot pools where practical.

A future tree may retain these brick records. Small entities may use a shallow
index or compact dense backend. A different backend may materialize bulk views;
that cost must be measured rather than hidden behind a zero-copy promise.

## One work list, safe batches, no per-brick owner field

```csharp
struct AutomataStageInputs
{
    ReadSnapshot Read;                  // Stable tick-start state.
    NativeArray<RequiredBrick> Bricks;   // Built ONCE for all hooks.
    NativeArray<WorkBatch> Batches;
    PendingEdits Writes;
}

struct RequiredBrick
{
    int3 Origin;                        // Entity-local voxel coordinates.
    RequiredFlags Flags;
}

struct WorkBatch
{
    BatchContext Context;               // Shared entity/storage references.
    Range BrickRange;                   // Slice of Bricks.
}

PrepareAutomataStage()
{
    FreezeCommittedReads();
    foreach (group in backend)
    {
        start = Bricks.Count;
        backend.AppendRequiredBricks(group, Bricks);
        backend.AppendSafeBatches(group, Range(start, Bricks.Count), Batches);
    }
}

inputs = world.PrepareAutomataStage();
h = inputs.Schedule(wireKernel);
h = inputs.Schedule(plantKernel, after: h);
h = inputs.Schedule(fernKernel, after: h);
Complete(h);
changes = world.CommitAutomataStage(inputs);
```

The collector can append boundaries while traversing sectors; no second selection
or sort is required. Batch membership provides temporary exclusive write access.

| Backend mutation contract | Permitted batch partition |
|---|---|
| Shared buffers may relocate/grow during mutation | Exclusive storage groups, initially sectors |
| Stable committed data and independent pending brick outputs | Disjoint brick ranges, including within one sector |

Current Titania automata already schedule individual bricks; client replication
uses exclusive sectors. Forcing sector-exclusive automata scheduling could reduce
parallelism in a few dense sectors. Preserve the existing contract in the first
adapter and measure alternate partitions separately. Splitting a list alone does
not make shared allocation, map insertion, or flag aggregation safe.

## Bound automata access and sparse pending writes

```csharp
Execute(ref BrickContext brick)
{
    var blocks = brick.ReadSlot<Block>(BlockSlot);
    var neighbors = brick.Neighborhood(radius: 1);

    foreach (p in brick.SampleCoordinates)
    {
        next = ComputeNext(blocks[p], neighbors, p);
        brick.WriteSlot(BlockSlot, p, next);
    }
}

WriteSlot(slot, p, value)
{
    if (value == CurrentPendingOrCommittedValue(slot, p)) return;
    EnsurePendingPayload(slot); // On first change: copy this brick-slot only.
    pending[slot][p] = value;
    AccumulateLocalChanges(slot, p);
}

Commit()
{
    CompleteWritersAndRequiredReaders();
    PublishPendingReferencesAndNewSpatialEntries();
    EmitOneAccumulatedChangePerChangedBrick();
    RetireOldPayloadsAfterReadersFinish();
}
```

All hooks read tick-start state; overlapping writes are chained and follow hook
order. New required positions enter the next stage's work list. Writers stay
inside their destination brick. Cross-brick writes need an edit queue or a
separate scheduling contract. Advanced kernels may acquire a writable span and
explicitly report changed slots/bounds afterward.

Neighborhood caches are per concurrent operation, not permanently attached to
every brick. For the initial 8-cubed layout, 27 pointers occupy 216 bytes per slot.

```csharp
neighbors.GetLocalSlot<Meta>(MetaSlot, p); // This entity, even in local air.

sample = neighbors.SampleOccupant(p);     // Local first, then deterministic alien.
sample.Block;
sample.GetSlot<Meta>(MetaSlot);            // Same source voxel as sample.Block.
sample.WorldCenter;
```

The stage read context uses consistent entity poses and storage revisions. Alien
lookup uses existing spatial candidates; the planner need not rebuild a separate
world index for every automaton.

## Exposed APIs compared with today

| Current exposure | Proposed exposure |
|---|---|
| `VoxelEntityData.GetBlock/GetSlot` | Keep |
| `VoxelEntity.GetBlock/GetSlot` | Keep; binding handled internally |
| `VoxelEntityData.SetBlock/SetSlot` | Keep between stages; bound writers within jobs |
| `VoxelEntity.SetBlock`; Host-only `SetSlot` | Keep current behavior initially; remote slot writes need an explicit command API |
| `.sectors`, `.sectorNeighbors` | Private backend details |
| `AddSectorAt`, `RemoveSectorAt` | Backend-only; consumers use import, clear-region, or residency operations |
| `SectorHandle.GetBrick/GetBrickPtrAtBlock` | `data.OpenBrick(key).ReadSlot<T>(slot)` |
| Sector brick enumerators | `data.EnumerateBricks(bounds, selection)` |
| `BrickInfo` exposing sectors | Bound `BrickContext` |
| `BricksRequiredUpdate` | Keep once-per-stage list; add safe batch ranges |
| `SectorNeighborhoodReaderHelper` | `brick.Neighborhood(radius)` |
| Sector snapshot activation/application | World stage prepare/commit |
| Direct aux-buffer access | `brick.ReadAux<T>(kind)`; derived passes receive write access |
| Sector serializer | Bulk page codec over brick-slot spans |

Selections distinguish allocated storage, non-default slot content, occupied
Blocks, and required work. Missing/default values must not be confused with
inactive simulation. Use existing enumerators inside the initial adapter.

## Other systems

```csharp
// After automata commit:
PropagateLocal(changes);                 // Required-work flags, including boundaries.
RefreshOccupancy(changes);
RefreshPhysicsInfo(geometryRequiredWork);
physics.Step();                         // Exact committed spans and aux masks.
PropagateAlien(changes, overlapGraph);   // Existing targets only; no allocation.

// Replication and rendering:
replication.Publish(changes);           // Spatial identity + revisions, not pool IDs.
renderBricks.Update(boundData, changes);
renderGroups.Assign(renderBricks);      // Independent of storage-sector boundaries.
blas.Update(renderGroups);

// Persistence:
using snapshot = data.CaptureSnapshot();
codec.WritePages(snapshot.EnumerateBricks(bounds, PersistedData));
// Copy/compress slot spans; no GetSlot call for each voxel.
```

Preserve dirty-source versus required-target flags. Local propagation may arrange
missing local work regions; alien propagation marks existing target bricks only.
Initially retain the serial alien flag merge, since sources can share targets.
Physics binds Block, occupancy, PhysicsInfo, and key masks once per brick. Physics
work is selected after committed geometry changes, independently of the earlier
automata work list.

Persistence records coordinates, layouts, slot masks, and payloads. Allocator
freelists are not part of the portable format. An explicitly versioned backend
checkpoint is an optional fast path. Async saves retain a consistent snapshot;
concurrent edits can extend old payload lifetimes and increase memory use.

## Optional LOD content

```csharp
struct LodArea
{
    Bounds Coverage;
    LodAreaRef children[8];
    PageRef coarseContent;             // Load without loading detailed children.
    Revision SourceRevision;
    bool Stale;
}

// Once per commit; deduplicate affected ancestors:
lod.Invalidate(changes);

// Budgeted work outside the voxel loop:
lod.RebuildVisibleStaleAreas(budget);
// Check source revisions before publishing completed work.
```

Storage depth and visual LOD level are separate. Uniform tree values are exact
compression; coarse representations of detailed geometry require an explicit
reduction rule. Keep previous coverage until replacement content is ready.
Exact spatial lookup, occupancy, and physics inputs must be valid before their
consumers run; distant visual LOD can lag. Bounds may conservatively delay
shrinking, but cannot omit newly occupied space.

## Source grounding and next step

Source inspected on 2026-09-09: Caelix `8ca605d`, Core `3990704`, Physics `84792bb`,
Titania `135225a`, including working-tree content. These identify inspection
context, not clean or tested benchmark baselines.

- [Entity data](../../../Caelix-family/Caelix-Core/Runtime/VoxelEntityData.cs)
- [Slot storage](../../../Caelix-family/Caelix-Core/Runtime/Sector.Slots.cs)
- [Current work records](../../../Caelix-family/Caelix-Core/Runtime/BrickInfo.cs)
- [Current collector](../../../Caelix-family/Caelix/Runtime/Simulation/Utils/CollectBrickJob.cs)
- [Component reads and writes](../../../Caelix-family/Caelix/Runtime/Client/VoxelEntity.cs)
- [Physics bulk access](../../../Caelix-family/Caelix-physics/Caelix.Physics/Runtime/VoxelBodyData.PhysSlots.cs)
- [WireWorld](../../Assets/Scripts/Dynamics/WireWorld.cs)
- [Benchmark proposal](voxel-benchmark-suite-proposal.md)

Establish the baseline first. Then wrap the current layout, add independent slot
allocation, and compare each change independently. A deeper index and LOD cache
are subsequent experiments. The performance boundary is batch/brick binding
followed by concrete span-based loops; no zero-overhead claim is established yet.
