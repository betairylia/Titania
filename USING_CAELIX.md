# Using Caelix

This guide explains how to build with Caelix from the outside: what the engine
models, how to set up a scene, which APIs are intended for gameplay code, and
which systems are currently limited or experimental.

The examples assume a Unity project that has the Caelix package installed and
can reference the `Caelix` namespace. Caelix is currently a Unity package for
Unity `6000.5` with Burst, Collections, Entities, Mathematics, and URP
dependencies.

## Mental Model

Caelix is an entity-based voxel engine. A scene contains one `CaelixWorld`,
and the world owns a list of `VoxelEntity` components. Each `VoxelEntity` has its
own local voxel coordinate space, transform, sectors, bricks, and blocks.

The important levels are:

| Level | Meaning | Size |
| --- | --- | --- |
| Block | One full cubic voxel cell | `1 x 1 x 1` local voxel units |
| Brick | Sparse allocation unit containing blocks | `8 x 8 x 8` blocks |
| Sector | Large spatial chunk containing bricks | `16 x 16 x 16` bricks |
| VoxelEntity | Transformable collection of sectors | Any number of sectors |
| CaelixWorld | Tick owner for entities, automata, physics, and renderers | Scene-level singleton |

Every block is either a whole cube or empty. Caelix does not currently support
partial voxel shapes, slopes, per-block collision meshes, or non-uniform block
sizes.

Each `VoxelEntity` can translate and rotate through its Unity `Transform`.
Entity scale is assumed to be exactly `1`. Do not scale voxel entities; scaled
entities break the engine's neighborhood, alien-read, AABB, physics, and render
assumptions.

## Blocks

`Block` is the atomic storage type. It is a fixed 16-bit value.
Titania stores separate per-voxel metadata in a sector slot.
`Block.Empty` means all block bits are zero.

Use `block.isEmpty` when deciding whether a voxel is empty.

Example block creation:

```csharp
using Caelix;

Block empty = Block.Empty;

// Raw 16-bit block ID.
Block byId = new Block(123);

// RGB values are 5-bit channels: 0..31.
Block red = new Block(r: 31, g: 0, b: 0, emission: false);
Block glowingWhite = new Block(r: 31, g: 31, b: 31, emission: true);

// Normalized color values are quantized into 5-bit channels.
Block blue = new Block(r: 0.1f, g: 0.2f, b: 1.0f, emission: 0.0f);
```

Current block storage is intentionally fixed-size. If a future gameplay feature
needs inventory-like or variable-length data, store that outside the voxel array
and refer to it through fixed-size metadata or an entity-level side table.

## Basic Scene Setup

A minimal runtime scene usually needs:

1. A GameObject with `CaelixWorld`.
2. A GameObject with `CaelixPhysicsWorld`, assigned to the world's
   `physicsWorld` field.
3. One or more GameObjects with `VoxelEntity`.
4. A renderer:
   - `VoxelMeshRendererComponent` for mesh rendering.
   - `CaelixRenderer` plus the URP renderer feature and ray tracing material
     setup for the ray traced path.
5. Optional camera interaction through `VoxelRayCast`.

`VoxelEntity` registers itself with `CaelixCoreWorld.instance` in `OnEnable`
and unregisters in `OnDisable`.

Important: `CaelixWorld.freeze` currently defaults to `true`. In that state
the world performs the first tick and then stops ticking. For a continuously
running scene, disable `freeze` in the inspector or in setup code.

Example scene bootstrap:

```csharp
using UnityEngine;
using Unity.Mathematics;
using Caelix;

public sealed class CaelixBootstrap : MonoBehaviour
{
    [SerializeField] private VoxelEntity entity;
    [SerializeField] private CaelixWorld world;

    private void Start()
    {
        world.freeze = false;

        // Create a small platform in the entity's local voxel space.
        Block stone = new Block(18, 18, 18, false);
        for (int z = 0; z < 16; z++)
        for (int x = 0; x < 16; x++)
        {
            entity.SetBlock(new int3(x, 0, z), stone);
        }
    }
}
```

## Coordinate Spaces

The most common API, `VoxelEntity.SetBlock(int3 pos, Block block)`, uses entity
local voxel coordinates. The coordinate `(0, 0, 0)` is the first voxel cell in
the entity's local space, not Unity world space.

To convert from Unity world space to entity-local voxel coordinates:

```csharp
using Unity.Mathematics;
using UnityEngine;
using Caelix;

public static int3 WorldPointToVoxel(VoxelEntity entity, Vector3 worldPoint)
{
    Vector3 local = entity.transform.InverseTransformPoint(worldPoint);
    return (int3)math.floor((float3)local);
}
```

To convert a local voxel coordinate to a Unity world-space position:

```csharp
public static Vector3 VoxelToWorldPoint(VoxelEntity entity, int3 voxel)
{
    return entity.transform.TransformPoint(new Vector3(voxel.x, voxel.y, voxel.z));
}
```

Voxel coordinates can be negative. The sector lookup uses bit shifts and masks,
so positions outside sector zero are mapped into the correct sector and
sector-local block coordinate.

## Creating And Editing Voxels

Use `VoxelEntity.SetBlock` for gameplay-level edits. It creates a sector if
needed and allocates a brick when writing a non-empty block into an unallocated
brick slot.

```csharp
using Unity.Mathematics;
using UnityEngine;
using Caelix;

public sealed class BuildExample : MonoBehaviour
{
    [SerializeField] private VoxelEntity entity;

    public void BuildColumn(int3 basePos, int height)
    {
        Block wood = new Block(20, 12, 4, false);
        for (int y = 0; y < height; y++)
        {
            entity.SetBlock(basePos + new int3(0, y, 0), wood);
        }
    }

    public void RemoveBlock(int3 pos)
    {
        entity.SetBlock(pos, Block.Empty);
    }

    public bool IsOccupied(int3 pos)
    {
        return !entity.GetBlock(pos).isEmpty;
    }
}
```

Sparse storage behavior matters:

- Reading an unallocated sector or brick returns `Block.Empty`.
- Setting `Block.Empty` into an unallocated brick is a no-op.
- Allocated bricks are not automatically deallocated when they become empty.
- `Sector.NonEmptyBricks` currently means "allocated bricks after refresh", not
  guaranteed bricks containing non-empty blocks.

After large manual edits, the normal world tick will propagate dirty state and
update renderers. If you are writing custom editor tools or one-off generation
outside the world tick, make sure the relevant renderer path is asked to
regenerate or has dirty flags to consume.

## Importing MagicaVoxel Files

`VoxFileLoader` loads a MagicaVoxel `.vox` file into the same GameObject's
`VoxelEntity`.

Typical setup:

1. Add `VoxelEntity` to a GameObject.
2. Add `VoxFileLoader` to the same GameObject.
3. Set `voxFilePath` in the inspector.
4. Run the scene.

The loader swaps MagicaVoxel Y/Z into Unity-style coordinates:

```text
Vox X -> Caelix local X
Vox Y -> Caelix local Z
Vox Z -> Caelix local Y
```

Colors are quantized from 8-bit RGB to Caelix RGB555 by shifting each color
channel right by 3.

## Player Raycasts And Block Interaction

`VoxelRayCast` is a camera component that casts from the camera center through
all entities in a target world. It reports the hit entity, hit voxel position,
and hit normal in entity-local voxel space. Its built-in input handling uses:

- Left mouse: remove the targeted block.
- Right mouse: place the currently held block next to the targeted block.
- Middle mouse: copy the targeted block into the held block.

Setup:

1. Add `VoxelRayCast` to a Camera.
2. Assign `targetWorld`.
3. Optionally assign a `pointed` transform for hit visualization.
4. Either let `CaelixWorld` call `rayCaster.Tick()` or enable `autoTick` on
   the raycaster.

Example using the raycast result from another script:

```csharp
using Unity.Mathematics;
using UnityEngine;
using Caelix;

public sealed class PaintHitVoxel : MonoBehaviour
{
    [SerializeField] private VoxelRayCast rayCast;

    private void Update()
    {
        if (!rayCast.IsHitting || !Input.GetKeyDown(KeyCode.P))
        {
            return;
        }

        VoxelEntity target = rayCast.HitEntity;
        int3 pos = rayCast.HitPositionLocal;
        target.SetBlock(pos, new Block(31, 0, 20, false));
    }
}
```

## Automata And Tick Hooks

Caelix has a staged tick system. `CaelixWorld` currently runs:

- `automataStage`, called after required bricks are collected and alien read
  context is built.
- `physicsWorld.SimulateStep(...)`, after automata snapshots are applied and
  entity data is copied back.

Hooks must be registered before the first `Schedule()` call. Once a stage has
run, registering more hooks throws an exception.

For automata, the engine collects only bricks whose `requireUpdate` flags say
they need work. Automata should use the stage input list
`BricksRequiredUpdate`, not scan the whole world every frame.

### Managed Automata Example

This example is intentionally simple and main-threaded. It turns any required
brick's first voxel red.

```csharp
using Unity.Mathematics;
using UnityEngine;
using Caelix;
using Caelix.Tick;

public sealed class RedAutomataInstaller : MonoBehaviour
{
    [SerializeField] private CaelixWorld world;

    private void Start()
    {
        world.automataStage.RegisterHook(
            new ManagedHook<CaelixWorld.AutomataStageInputs>(inputs =>
            {
                Block red = new Block(31, 0, 0, false);

                for (int i = 0; i < inputs.BricksRequiredUpdate.Length; i++)
                {
                    CaelixCoreWorld.BrickInfo brick = inputs.BricksRequiredUpdate[i];
                    int3 pos = brick.BrickOrigin;
                    brick.Sector.SetBlock(pos.x, pos.y, pos.z, red);
                }
            }));
    }
}
```

Managed hooks are useful for prototypes and debugging, but they complete their
dependency before running and create a synchronization point. Use Burst jobs for
performance-critical automata.

### Burst Automata Reader Example

Automata that depends on neighboring voxels should use `AutomataReadContext` and
`VoxelNeighborhoodReader`. This hides local sector boundary reads and alien
entity fallback reads.

```csharp
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Caelix;
using Caelix.Tick;

public sealed class NeighborCountHook
    : BurstParallelJobHook<CaelixWorld.AutomataStageInputs, NeighborCountJob>
{
    protected override bool UseChaining => true;

    protected override NeighborCountJob PrepareJob(CaelixWorld.AutomataStageInputs inputs)
    {
        return new NeighborCountJob
        {
            Bricks = inputs.BricksRequiredUpdate.AsArray(),
            ReadContext = inputs.ReadContext
        };
    }

    protected override int GetBatchCount(CaelixWorld.AutomataStageInputs inputs)
    {
        return inputs.BricksRequiredUpdate.Length;
    }
}

[BurstCompile]
public struct NeighborCountJob : IJobParallelFor
{
    [ReadOnly] public NativeArray<CaelixCoreWorld.BrickInfo> Bricks;
    [ReadOnly] public AutomataReadContext ReadContext;

    public void Execute(int index)
    {
        CaelixCoreWorld.BrickInfo brick = Bricks[index];
        VoxelNeighborhoodReader reader = ReadContext.CreateReader(brick);

        for (int z = 0; z < Sector.SIZE_IN_BLOCKS; z++)
        for (int y = 0; y < Sector.SIZE_IN_BLOCKS; y++)
        for (int x = 0; x < Sector.SIZE_IN_BLOCKS; x++)
        {
            int3 p = brick.BrickOrigin + new int3(x, y, z);

            int occupiedNeighbors = 0;
            for (int d = 0; d < NeighborhoodSettings.neighborhoodCount; d++)
            {
                if (!reader.GetBlock(p + NeighborhoodSettings.Directions[d]).isEmpty)
                {
                    occupiedNeighbors++;
                }
            }

            // Example rule: become white when exactly 4 neighbors are occupied.
            Block next = occupiedNeighbors == 4
                ? new Block(31, 31, 31, false)
                : Block.Empty;

            brick.Sector.SetBlock(p.x, p.y, p.z, next);
        }
    }
}
```

Automata rules should normally be local block-state systems. Information should
move through neighbor reads and writes at roughly one voxel per tick unless the
system explicitly documents a different model.

### Local Reads Versus Alien Reads

`VoxelNeighborhoodReader.GetBlock` behaves as:

1. Read local data, including same-entity neighboring sectors.
2. If the local block is non-empty, return it.
3. If the local block is empty, sample overlapping alien entities at the center
   of the queried voxel.
4. Return the first non-empty alien block found, or `Block.Empty`.

This means local voxel data is authoritative. Alien data is a fallback occupancy
read, not a write target.

Use `GetLocalBlock` when a rule must ignore alien entities. Use `GetBlock` or
`IsVoxelSpaceOccupied` when a rule should treat overlapping voxel entities as
occupancy.

## Dirty And Require-Update Flags

Two names are easy to confuse:

- `dirty` means something changed this tick on the source side.
- `requireUpdate` means target-side work has been scheduled by propagation.

The normal flow is:

```text
Automata consumes requireUpdate
-> automata writes block changes
-> writes create dirty flags
-> dirty propagation converts dirty into next-tick requireUpdate
-> dirty flags are cleared
```

Do not use `dirty` as "needs automata now"; use `requireUpdate` for that.

Default `SetBlock` changes mark:

- `GeneralAutomata`
- `GeometryWithLocalNeighbor`
- `Geometry`

Adding a new brick also marks `BrickAdded`.

Local dirty propagation may create missing same-entity neighbor sectors when a
dirty boundary brick needs propagation. Alien dirty propagation does not create
target sectors or bricks; it only marks already allocated target bricks.

## Save And Load

`CaelixWorld.Save(path)` writes all registered entities to a `.cxw` file.
Each entity keeps a persistent GUID, transform, sectors, sector previews, and
compressed sector payloads.

```csharp
using System.IO;
using UnityEngine;
using Caelix;

public sealed class SaveLoadControls : MonoBehaviour
{
    [SerializeField] private CaelixWorld world;

    private string PathName => Path.Combine(Application.persistentDataPath, "world.cxw");

    public void Save()
    {
        world.Save(PathName);
    }

    public void Load()
    {
        world.Load(PathName);
    }
}
```

On load, `CaelixWorld` creates the saved entities, restores body state and
`requireUpdate`, and marks non-empty bricks for first-frame render upload.

## Rendering Options

Caelix currently has two renderer paths.

### Mesh Renderer

`VoxelMeshRendererComponent` is the practical fallback path for platforms that
do not support ray tracing. It builds mesh chunks for all tracked entities.

Setup:

1. Add `VoxelMeshRendererComponent` to a scene GameObject.
2. Assign a material using the voxel mesh shader.
3. Choose a chunk size, usually `32`.
4. Let `CaelixWorld` call its `Tick()` via the assigned
   `meshingRenderer` field, or enable the component's `autoTick`.

Call `RegenerateAllMeshes()` after large offline generation if the renderer has
not observed normal dirty flags.

### Ray Traced Renderer

`CaelixRenderer` manages ray tracing acceleration structures for sectors and
is intended for URP ray tracing setups. It requires the ray tracing materials,
renderer feature, and platform support to be configured correctly.

Use the mesh renderer when targeting platforms without DXR/ray tracing support.

## Streaming With InfiniteLoader

`InfiniteLoader` is an abstract base for load-radius sector streaming. A derived
loader implements `LoadSector(int3 sectorPos)` and calls `MarkSectorLoaded`
when the sector is ready.

Example procedural loader:

```csharp
using Unity.Collections;
using Unity.Mathematics;
using Caelix;

public sealed class FlatWorldLoader : InfiniteLoader
{
    public override void LoadSector(int3 sectorPos)
    {
        SectorHandle sector = SectorHandle.AllocEmpty();
        Block grass = new Block(4, 24, 4, false);

        for (int z = 0; z < Sector.SECTOR_SIZE_IN_BLOCKS; z++)
        for (int x = 0; x < Sector.SECTOR_SIZE_IN_BLOCKS; x++)
        {
            sector.SetBlock(x, 0, z, grass);
        }

        MarkSectorLoaded(sectorPos, sector);
    }
}
```

Current limitation: `CaelixWorld.TickWorldLoaders()` exists, but the call is
currently commented out in `CaelixWorld.Tick()`. Until that is wired back in,
call your loader's `Tick()` yourself or enable it from your own game loop.

## Physics Status

The voxel physics package is an experimental R&D system:

- `VoxelBody` can be attached to a `VoxelEntity`.
- Mass property jobs exist for voxel contents.
- `CaelixPhysicsWorld` wraps Unity Physics simulation settings.
- Contact resolution and body integration are active areas of research.

## Current Engine Limits

These are engine contracts, not just implementation details:

- Voxels are full cubes only.
- Voxel size is fixed and uniform in entity-local space.
- `VoxelEntity` scale must stay `1`.
- The active neighborhood is Moore: 26 neighbors including faces, edges, and
  corners.
- Block data is fixed-size `ushort`; no variable-length payloads in voxel storage.
- Local voxel data wins over alien fallback reads.
- Alien reads are occupancy reads only. Do not write through alien reads.
- Alien occupancy is sampled at the center of the queried local voxel.
- Alien dirty propagation marks existing allocated target bricks only; it does
  not allocate target sectors or bricks.
- Bricks are sparse by allocation, but allocated bricks are not automatically
  freed after becoming empty.
- `Sector.NonEmptyBricks` is currently a refreshed allocated-brick list.
- Sector and brick dimensions are fixed: `8 x 8 x 8` blocks per brick,
  `16 x 16 x 16` bricks per sector, `128 x 128 x 128` blocks per sector.
- Hook registration must happen before the first tick schedule for that stage.
- Infinite streaming is not currently driven by `CaelixWorld.Tick()`.
- Voxel physics is experimental and is not a production-stable rigidbody system.
- Ray traced rendering requires a correctly configured URP ray tracing platform;
  mesh rendering is the safer compatibility path.

## Recommended Development Practices

For gameplay code:

- Use `VoxelEntity.GetBlock` and `VoxelEntity.SetBlock` for ordinary block
  reads and writes.
- Use `VoxelNeighborhoodReader` inside automata jobs instead of manually
  converting among sector, entity, world, and alien coordinate spaces.
- Write automata as local block-state rules driven by `requireUpdate` bricks.
- Keep variable-size gameplay data outside voxel storage.
- Keep voxel entity transforms unscaled.

For engine changes:

- Add focused Editor tests under `Tests/Editor` when touching storage,
  topology, dirty propagation, alien reads, tick behavior, or save/load.
- Do not change sector size, brick size, topology, block payload size, or scale
  assumptions casually.
- Do not manually edit generated propagation mask tables unless the generator
  and related tests are updated together.
