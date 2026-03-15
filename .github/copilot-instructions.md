# Copilot Review Instructions — SmoothHorseAnimations

## Project overview

SmoothHorseAnimations is a BepInEx plugin for **Tainted Grail: Fall of Avalon** that eliminates horse animation jitter. The game runs its mount `Animator` at the physics tick rate (~30Hz via `AnimatePhysics`), causing visible stutter at higher framerates. This mod interpolates bone transforms between physics ticks so the horse and rider move smoothly.

It has a soft dependency on **BetterMounts** and is designed to coexist with it.

## Architecture

| File | Responsibility |
|---|---|
| `Plugin.cs` | BepInEx entry point + three Harmony patches (`VMount.OnInitialize`, `VMount.ToggleMountState`, `RigManager.CollectBoneMatrices`). |
| `MountSmoother.cs` | MonoBehaviour: bone capture in `FixedUpdate`, interpolation in `ApplyInterpolation()`, rider saddle repositioning. |

### Data flow

1. `VMount.OnInitialize` postfix — attaches a disabled `MountSmoother` to the mount GameObject.
2. `VMount.ToggleMountState` postfix — enables the smoother on mount, disables on dismount.
3. Each `FixedUpdate` — records that a physics tick happened this frame.
4. `RigManager.CollectBoneMatrices` prefix — calls `ApplyAllInterpolations()` right before the KandraRig renderer reads bone transforms. If a physics tick occurred this frame, captures new bone state; then interpolates all bones between prev/curr using time-based alpha.

## Key review concerns

### BetterMounts compatibility
- Head bones are **excluded** from interpolation (filtered by `HeadBoneFilter` constant) to avoid conflict with BetterMounts' `HorseLookAt` feature.
- The `OnInitialize` patch uses `[HarmonyAfter("BetterMounts")]` to ensure the smoother attaches after BetterMounts has finished its setup.
- Any new bone filtering should maintain this compatibility.

### Bone lifecycle
- `OnEnable` re-initializes bone references from scratch via `InitializeBones()` every time. This is intentional — the game rebuilds the visual hierarchy during building transitions, invalidating old bone references.
- `CollectBones()` uses `KandraRig.bones`, **not** `SkinnedMeshRenderer.bones`. The game uses a custom KandraRig renderer; `SkinnedMeshRenderer` will not find the correct bones.
- Null bone checks in the interpolation loops are required — individual bones can be destroyed mid-frame.

### Interpolation correctness
- The `TeleportThreshold` constant prevents interpolation artifacts when bones jump large distances (scene transitions, fast travel). Changes to this value should be tested with scene changes.
- `CaptureBoneStates()` must only run when `_lastFixedFrame == Time.frameCount` — running it every frame would overwrite the previous physics state and eliminate the interpolation window.
- Bone transforms use `localPosition`/`localRotation`, not world space. This is critical for correctness when the mount root moves.

### Rider positioning
- `RecomputeRiderPosition()` recomputes `MountingParent.position` from the interpolated `DynamicSaddlePosition` plus `InitialSaddleToSpineOffset`. Without this, the rider floats at the un-interpolated physics position while the horse mesh is interpolated, causing visible desync.
- The offset is applied along the mount's local `up` and `forward` axes, not world axes.

### Static registry
- `ActiveSmoothers` is a static `List<MountSmoother>` iterated by the Harmony prefix. It is cleaned up on `OnDisable`/`OnDestroy` and defensively pruned during iteration (null/disabled entries removed in reverse order).
- The Harmony prefix runs on **every** `RigManager.CollectBoneMatrices` call, not just for mounts. When no smoothers are active, the list is empty and the loop is a no-op.

## Build system

- The `.csproj` uses `EnableDefaultCompileItems=false` — new `.cs` files **must** be added as `<Compile Include="..."/>` entries or they won't compile.
- Game DLLs in `lib/` are proprietary and must never be committed.
- The GitHub release workflow packages a pre-built DLL from `dist/`, not from CI build output.
- Build with `dotnet build -c Release`. Deploy by copying the DLL to `BepInEx/plugins/`.

## Code style

- Use `LogDebug` for routine tracing (attach, mount/dismount, destroy). Use `LogInfo` for significant lifecycle events (bone initialization success with count).
- Use `LogWarning` for recoverable issues (missing animator, no bones found). Use `LogError` for failures that break functionality.
- Never use empty `catch { }` blocks — at minimum log the exception.
- All Harmony postfixes wrap their body in try/catch to prevent exceptions from propagating into game code.
- Keep methods under ~40 lines where practical; extract named helpers for distinct logical steps.
- Name magic numbers as constants at the top of the class.
