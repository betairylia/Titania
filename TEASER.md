# Teaser sequencing

Timeline-driven cutscenes for the engine teaser, plus offline frame capture.

Design goal: **nothing in the sequence holds a scene reference.** Timeline track bindings and
ExposedReferences live on the `PlayableDirector` *component*, so anything bound during Play Mode is
thrown away when Play Mode ends. The clips here carry only strings, and strings live in the
`TimelineAsset` — a project asset that survives. That is what makes it safe to author, retime and
re-aim the whole teaser while the game runs.

It also solves a second problem: the ball and the contraption are spawned at runtime by a `.vxw`
load, so at author time there is no object to bind to. They are named by **persistent GUID**, which
is round-tripped through the save file.

## Files

| File | Role |
|---|---|
| `Assets/Scripts/Teaser/TeaserDirector.cs` | The hub. Transport, handoff, shot jumps, the API every clip calls. |
| `Assets/Scripts/Teaser/TeaserControlGate.cs` | Who drives: player input, free camera, HUD groups. |
| `Assets/Scripts/Teaser/TeaserCapture.cs` | Offline frame capture (`Time.captureFramerate` + PNG dump). |
| `Assets/Scripts/Teaser/TeaserActors.cs` | GUID / name → live `VoxelEntity` or `Transform`. |
| `Assets/Scripts/Teaser/TeaserConsoleCommands.cs` | `/entity`, `/teaser`, `/capture`. |
| `Assets/Scripts/Teaser/Timeline/*.cs` | The five clip types. |

Engine-side changes: `DevConsole.Run(string)` runs a command with no console shown;
`TitaniaRayCast` gained `PlayerInputEnabled`, `CursorPreviewSuppressed`, `SetFrozen`,
`BeginScriptedDrag` / `EndScriptedDrag`.

## Clip types

Add them to a **Playable Track** (right-click the track → the clip names appear).

| Clip | What it does |
|---|---|
| `TeaserConsoleCommandClip` | Runs console command lines on clip start and on clip end. The general-purpose lever. |
| `TeaserUiVisibilityClip` | Shows the named HUD groups, hides the rest; toggles the 3D voxel cursor. |
| `TeaserScriptedDragClip` | Holds a body with the physics wand for the clip's length, aimed at a scene Transform instead of the camera. Grab point: a voxel coordinate, a scene marker, or the centre of mass. |
| `TeaserPlayerControlClip` | Hands control to the player. `WaitForKey` pauses the sequence; `ClipDuration` does not. |
| `TeaserCameraTargetClip` | Points a Cinemachine camera's Follow / LookAt at a runtime entity, optionally at one voxel of it. |

## Scene setup (do this in Unity — it cannot be scripted from outside)

1. **Timeline asset.** Select an empty GameObject, name it `Teaser`, then
   `Window → Sequencing → Timeline → Create`. This adds a `PlayableDirector` and a `.playable`
   asset. Save the asset under `Assets/Teaser/`.
2. **Director.** Add `TeaserDirector` to the same GameObject. Leave `Play On Start` off while
   iterating.
3. **Control gate.** Add `TeaserControlGate` to any GameObject. Fill in:
   - `Ray Cast` → the camera's `TitaniaRayCast`.
   - `Free Cam` → the camera's `FreeCam`.
   - `Hand Inventory` and `Tool Inventory` → found automatically; leave them empty unless the
     scene has more than one.
   - `Extra Player Scripts` → anything else the player drives. A GameObject dropped on a
     `MonoBehaviour` slot picks whichever component comes first, so drag the **component header**
     from the Inspector instead.
   - `Ui Groups` → one entry per group, e.g. `hud` (the HUD canvas), `crosshair`, `palette`.
     A clip asks for groups by these names.
   - `Player Ui Groups` → what the player sees when they have control. Empty means everything.
4. **Capture.** Add `TeaserCapture` to any GameObject. Set `Capture Frame Rate` to **60** — see the
   frame-rate note below.
5. **Cameras.** Make one `CinemachineCamera` per shot and name each one clearly
   (`Cam_Rail`, `Cam_Cave`, …). Drive them from a **Cinemachine Track**, not an Animation Track on
   the camera transform: handing the camera back to the player is then a blend, not two scripts
   fighting over one Transform.
   - Using a spline dolly? Add `CinemachineSplineLiveEdit` to that camera. See below.
6. **Markers.** Add empty GameObjects for drag targets and aim points (`DragTarget_Door`,
   `Anchor_Lever`). Clips find them by name, so they never need binding.

## Authoring loop

1. Enter Play Mode. Set the world up (`/load`, `/tick run`).
2. Open the console (`` ` ``) and run `/entity list`. Copy the GUID of the ball and of the
   contraption. This is the only way to name a runtime entity in a clip.
3. Build the sequence in the Timeline window **while playing**. Clip fields take the GUIDs.
4. `F5` restarts the sequence, `F6` / `F7` jump between the shots listed on `TeaserDirector`,
   `F9` toggles capture. All rebindable on the component.
5. Leave Play Mode. The `TimelineAsset` keeps everything.

## Mapping the planned teaser

| Beat | How |
|---|---|
| Unfreeze a ball by GUID | `TeaserConsoleCommandClip` → `/entity unfreeze <guid>` |
| Camera follows the ball down the rail | `TeaserCameraTargetClip` → camera `Cam_Rail`, follow `<guid>` |
| Into the cave | Cinemachine Track blend to `Cam_Cave` |
| Player finishes the contraption | `TeaserPlayerControlClip`, mode `WaitForKey`, ui groups `crosshair,palette` |
| Player presses Space | Sequence resumes; control returns |
| Scripted drag on the contraption | `TeaserScriptedDragClip`, entity `<guid>`, target `DragTarget_Door` |
| Camera fakes the drag, then leaves | `TeaserCameraTargetClip` with LookAt `DragTarget_Door`, then blend away. The drag clip keeps running, so the door stays open. |
| Clean shots | `TeaserUiVisibilityClip` with empty groups. The drag spring is a world-space line renderer, not HUD, so it stays visible. |

## Spline dollies in Play Mode

Cinemachine caches a scaled copy of the spline. The check that catches a **moved knot** is guarded
by `!Application.isPlaying` — comparing every control point each frame is too expensive to do
always. So dragging a knot updates the path in Edit Mode and does nothing in Play Mode: the camera
keeps flying the old route.

`CinemachineSplineLiveEdit` calls Cinemachine's own remedy, `InvalidateCache()`, each frame. Add it
to the camera while blocking out a shot. Its body is compiled out of a build, so it costs nothing
there.

The knots are still scene state, so Play Mode edits are discarded when you stop. Before leaving
Play Mode: right-click the `SplineContainer` header → **Copy Component**, leave Play Mode, then
**Paste Component Values**.

## Recording

Recording happens **in a build** — the editor cannot hit the frame rates, and a build is what the
teaser should show. Authoring stays in the editor: Timeline has no runtime editor, so the sequence
must be finished before the build.

`TeaserCapture` sets `Time.captureFramerate`, which stops Unity from following the clock: every
frame advances time by exactly 1/fps no matter how long the frame really took. A frame that needs
half a second to ray trace still counts as one frame.

- No dropped frames, at any render cost.
- Two takes of the same sequence come out identical.
- The three clocks line up: one world tick per frame, one Timeline step, one video frame.

Frames go to `<exeDir>/capture/<take>/frame_000123.png`, with an `encode.cmd` beside them that runs
ffmpeg.

**Do not point OBS or ShadowPlay at a capturing build.** Those record real time, which is exactly
what this switches off; the video would run at the wrong speed. Pick one method.

### Frame rate — the one number that matters

`VoxelisXWorld.Update` runs **exactly one tick per rendered frame**, with a fixed
`dt = 1 / targetTPS`. The simulation therefore runs at the frame rate, not at real time.
`TitaniaCore` caps the editor at 60 fps, and `targetTPS` defaults to 100, so what you author is
already 0.6× real time.

That is fine, and it is why `Match World Tick Rate` is **off** by default. Capture at the same 60 fps
you author at, and the recorded motion matches the motion you blocked out. Turning the option on
gives real-time-correct physics that will not match your blocking.

### Build checklist

- Windows Standalone is already locked to D3D12, so DXR works. Check the first build on screen
  anyway, in case shader stripping drops the ray tracing shaders.
- Copy the `.vxw` save into `<exeDir>/saves/`.
- Use a Release build for speed; make one Development Build first to read the logs.
- After a hard camera cut the temporal denoiser has no history. Hold a few frames, or blend.
- The frame dump has no usable audio. Add music in the edit.

### The interactive segment

Offline capture makes the player segment feel like slow motion. `Pause Capture During Player
Control` (on by default) stops capturing while the player has the controls and reports the gap when
the take ends. Record that part as a separate real-time take and cut the two together.

## Console reference

```
/entity list [filter]              list entities with GUID, state and name
/entity info <ref>                 GUID, state and position
/entity freeze|unfreeze <ref>      same rules as the physics wand (protected stays protected)

/teaser play|restart               rewind and play
/teaser stop                       stop; player gets control
/teaser resume                     take control back from the player
/teaser shot <n>                   jump to a named shot
/teaser drag <key> <entity> [target] [anchor]
/teaser release <key>
/teaser ui [groups]                comma-separated HUD group names; empty hides everything
/teaser status

/capture start|stop|toggle|status
```

`<ref>` is a 32-hex-digit GUID or a GameObject name. Prefer the GUID: names are not unique.

A drag anchor written as `x,y,z` is read as a voxel in the entity's local space; anything else is
taken as the name of a scene Transform. Middle-click a voxel with the BreakPlace tool to read its
coordinate out of the Unity log.

## Aiming at a voxel

Both the drag clip and the camera clip can name one voxel of an entity instead of the whole body,
in that entity's own local coordinates.

Local coordinates are the point. A world-space marker names the right part of a body only while the
body is still in the pose it was in when you placed the marker; a voxel coordinate keeps naming the
same physical voxel however the body later moves or turns.

- `TeaserScriptedDragClip` → `Use Anchor Voxel` + `Anchor Voxel`. Grabs that voxel instead of the
  centre of mass.
- `TeaserCameraTargetClip` → `Use Follow Voxel` / `Use Look At Voxel` + the coordinate. Cinemachine
  needs a Transform, so a proxy object is parented to the entity at that voxel and inherits its
  motion. Proxies are reused, and die with their entity on a `/load`.
