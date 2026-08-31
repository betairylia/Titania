# Titania `unity.exe` project manual

Last verified: 2026-08-31

This file contains Titania-specific Unity CLI knowledge. For the complete CLI command reference, read the vendor-maintained global manual at `/mnt/c/Users/betairya/.codex/AGENTS.md`.

## Maintenance contract

- Treat `unity.exe help <command>`, `unity.exe status`, `unity.exe list`, and live command schemas as authoritative.
- Refresh the global vendor manual with `unity.exe skill refresh` after a Unity CLI upgrade.
- Update this file when `ProjectSettings/ProjectVersion.txt`, `Packages/manifest.json`, test discovery, installed build targets, enabled build scenes, or recommended validation commands change.
- Record stable project facts here. Do not record transient Editor PIDs or server ports.

## Project snapshot

| Item | Last observed value |
|---|---|
| Windows project path | `F:\RP_Games\Titania` |
| WSL project path | `/mnt/f/RP_Games/Titania` |
| Unity CLI | `1.0.0-beta.5` |
| Unity Editor | `6000.5.6f1` |
| Pipeline package | `com.unity.pipeline` `0.5.0-exp.1` |
| Test Framework | `com.unity.test-framework` `1.7.0` |
| Connected-editor tools | 142 tools from `unity.exe list` |
| Tests | 227 EditMode; 0 PlayMode |
| Active build target | `StandaloneWindows64` |
| Installed build targets | `StandaloneWindows`, `StandaloneWindows64` |
| Enabled build scene | `Assets/Caelix/Scenes/SampleScene.unity` |

The test inventory comes from the `Caelix.Core.Tests`, `Caelix.Physics.Tests`, and `Caelix.Tests` assemblies. The testable packages are `ink.irylia.caelix.core`, `ink.irylia.caelix.physics`, and `ink.irylia.caelix`.

## Command distinctions

- `unity.exe pipeline list`: list Editor instances and Pipeline package state.
- `unity.exe status`: show live connected-Editor state; require `ready` before live commands.
- `unity.exe list`: list the tools registered by the connected Editor's Pipeline package.
- `unity.exe command`: list the same live command surface with query and schema options.
- `unity.exe command <tool> [args]`: invoke a tool in the connected Editor.
- `unity.exe test`, `unity.exe build`, and `unity.exe run`: launch a headless Editor process; prefer them when no Editor is connected or when an isolated batch-mode run is required.

Never use `unity.exe pipeline list` as tool or validation-pipeline discovery.

## Discovery recipes

```bash
unity.exe --version
unity.exe status
unity.exe list
unity.exe command --query recompile --detail full
unity.exe command --query run_tests --detail full
unity.exe command --query audit --detail full
unity.exe command --query build --detail full
```

Use `unity.exe --json ...` when the result will be parsed.

## Validation recipes

### Compile through a connected Editor

```bash
unity.exe command recompile
unity.exe command recompile_status
unity.exe command get_console_logs --severity Error --limit 200
```

Poll `recompile_status` until `completed` or `up_to_date`. Treat `failed: true`, returned compiler errors, or new Error-level console entries as failure.

### Discover and run tests through a connected Editor

```bash
unity.exe command list_tests --mode EditMode
unity.exe command run_tests --mode EditMode
unity.exe command test_status
```

Poll `test_status` until the asynchronous run finishes. Use `--filter <pattern>` on `run_tests` for a targeted suite. There are currently no discovered PlayMode tests.

### Run tests in an isolated headless Editor

```bash
unity.exe test . --mode EditMode --output Temp/test-results/editmode.xml
```

Do not launch an isolated run against the same project while the Editor is using it unless the CLI explicitly supports that workflow; prefer the connected-Editor commands in that case.

### Gameplay play-test state

- `SampleScene` intentionally starts with no enabled `VoxelEntity` objects. An empty startup state is not a valid physics or interaction test state.
- Before a play-tester reports a physics or tool interaction as untestable, it must try to prepare a valid test state.
- First, verify whether the `phys-debug` save is available. If it is available, use the developer console command `/load phys-debug` as the preferred candidate setup. This CLI workflow is not yet verified, so report any automation gap accurately.
- If no suitable save is available, use a dedicated `codex-playtest` save or scene when one exists. Do not create or persist this fixture as part of a read-only play-test.
- A runtime-only setup through `unity.exe command eval` is acceptable when it does not save project changes. It must place the camera and entities deliberately.
- For a Freeze/Move drag test, the center camera ray must hit an unprotected `VoxelEntity` with an enabled `VoxelBody` inside the ray-cast distance. Verify the placement with a Game View capture or a ray query before testing input.
- Stop Play Mode and remove all temporary runtime captures after the test.

### Project Auditor

```bash
unity.exe command audit --output Temp/pipeline-audit/titania.csv
unity.exe command audit_status
```

Poll `audit_status` until `completed`, then inspect the CSV. The Pipeline command surface currently exposes both commands.

Project Auditor currently returns `unavailable` because `com.unity.project-auditor-rules` is not installed. Do not treat this as a completed audit.

### Build validation

```bash
unity.exe command get_build_settings
unity.exe command list_build_targets
unity.exe command build --target StandaloneWindows64 --dry_run true
```

For a real connected-Editor build, provide an explicit `--outputPath`, omit `--dry_run`, and poll `unity.exe command build_status` until completion. For an isolated build, use:

```bash
unity.exe build . --target StandaloneWindows64 --output-path Builds/Titania.exe
```

The top-level build command guards against a dirty worktree. Add `--allow-dirty-build` only after confirming that building the current uncommitted state is intentional.

## Current live observations

At the last verification, `unity.exe status` reported one `ready` Titania Editor. Unity reported no compiler errors. All 227 EditMode tests passed. The `StandaloneWindows64` dry-run build was valid. These are observations, not durable guarantees; re-run the commands for every validation claim.
