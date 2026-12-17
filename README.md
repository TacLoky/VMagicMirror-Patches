# VMagicMirror Patches — Bone Motion, Wind Filter, MSAA & Exit Fix

[简体中文](README.zh-CN.md)

An unofficial, source-only patcher for **VMagicMirror v5.3.0 on Windows**. This project is not affiliated with or endorsed by [malaybaku/VMagicMirror](https://github.com/malaybaku/VMagicMirror). It modifies local assemblies; it does not distribute the app, avatars, Unity, or compiled dependencies.

Use a clean, writable copy first. Keep an untouched installation and check the app's license before modifying or redistributing anything.

## Modules

| PowerShell name | Effect |
| --- | --- |
| `BoneMotion` | Loops local transforms on named VRM 1.0 accessory bones after normal animation. No motion file means no playback. |
| `WindFilter` | Cancels external wind on selected VRM 1.0 SpringBone branches without disabling wind on hair or other joints. |
| `JawResponse` | Applies a deadzone and power curve to mouth presets and selected custom expressions, independently of bone motion. |
| `AntiAlias` | Sets URP render scale and hardware-limited MSAA for the pipeline, cameras and Spout texture. Higher settings cost GPU time and memory. |
| `IpcDelay` | Changes three Unity-side shared-memory polling waits from 1 ms to 8 ms by default. Longer waits can reduce wakeups at the cost of latency. |
| `ConfigExitFix` | Treats cancellation of device polling during shutdown as normal completion. Other exceptions still take the original failure path. |
| `ConfigTab` | Adds **Patches** beside Home in the main control panel. Included in `All`; install separately with `-Modules ConfigTab`. |

## Quick start

Requirements: Windows PowerShell 5.1 or newer, .NET Framework 4.8 with `csc.exe`, and write access to the repository and app copy. No Unity installation or .NET SDK is required. Close both **VMagicMirror** and **VMagicMirrorConfig**.

Run from the repository root in PowerShell. Replace the example path with the directory containing `VMagicMirror_Data` and `ConfigApp`.

```powershell
$app = 'C:\Apps\VMagicMirror'
.\scripts\Apply-Patches.ps1 -AppDir $app
```

The default is `-Modules All`. For a smaller installation, use this **instead**:

```powershell
.\scripts\Apply-Patches.ps1 -AppDir $app -Modules WindFilter,JawResponse,IpcDelay -IpcDelayMs 6
```

The first run downloads [Mono.Cecil 0.11.6](https://www.nuget.org/packages/Mono.Cecil/0.11.6) from NuGet, checks the package SHA-256 and extracts `lib/net40/Mono.Cecil.dll` into `.cache/`. For offline use, supply `-CecilPath 'C:\Tools\Mono.Cecil.dll'` or place that trusted DLL in `.cache/`. The script compiles the patcher for Windows .NET Framework and builds the runtime against the selected app's managed assemblies only when needed.

The script backs up each affected DLL once, checks the rewritten IL before replacement and runs a separate read-only `--verify` pass. Reapplying the same selection does not stack hooks. Selections are **additive**: to remove a module, restore first, then apply the desired set. Keep `.cache/` to reuse identical builds.

## Configuration

Open the main VMagicMirror control panel → **Patches**. **Save, then fully exit and restart VMagicMirror**; there is no hot reload. Reload discards unsaved edits; Open folder shows the shared settings directory. Labels follow Windows UI culture (Chinese or English fallback). Uninstalled hooks are disabled. Installing only the tab does not patch Unity.

- Browse for a motion JSON under `VmmPatches`, or enter its relative path. Inline `clips` take precedence. Separate excluded wind prefixes with English commas.
- Jaw presets use `(deadzone, gamma)` = default `(0.04, 1.6)`, linear `(0, 1)` or gentle onset `(0.08, 2)`. Leave the selection alone to retain custom values. Choose MSAA `1/2/4/8` and RenderScale `0.5–2` (decimal point); `followAppStyle` still applies.
- Saving retains other fields and refuses unreadable, invalid or externally changed JSON. Fix the file and reload before retrying. Keep the entire v5.3.0 `ConfigApp` directory: the installer compiles `VmmPatches.ConfigUi.dll` on demand against its bundled .NET 8 WPF, System.Text.Json and System.Reflection.Metadata assemblies using Framework `csc.exe`. The main window loads it explicitly without editing BAML or the dependency manifest. If the tab is skipped, check `ConfigApp\ConfigTab.log`.

Edit `<AppDir>\VmmPatches\vmm-patches.json` and restart the app. The installer seeds [the example](configs/vmm-patches.example.json) only if absent. Missing or unreadable settings fall back to defaults. Each runtime section has an `enabled` switch (default `true`); a switch cannot install a missing hook.

| Key | Default and meaning |
| --- | --- |
| `logging` | `false`. Enable diagnostics in `VmmPatches\runtime.log`. |
| `boneMotion.clips` | `[]`. Inline clip objects, tried in order. The first valid match plays. |
| `boneMotion.file` | `"bone-motion.json"`. One clip, relative to `VmmPatches`, read only when `clips` is empty. |
| `windFilter.modelNames` | `[]` matches all avatars; otherwise a case-insensitive list of VRM metadata names. |
| `windFilter.excludeBonePrefixes` | `["breast_"]`. Case-insensitive prefix on the joint or an ancestor up to the avatar root. An empty list excludes nothing. |
| `jawResponse.deadzone` / `gamma` | `0.04` / `1.6`. For input `x`, output is `clamp01((x-deadzone)/(1-deadzone)) ^ gamma`. Use `0 ≤ deadzone < 1` and `gamma > 0`. |
| `jawResponse.customExpressions` | `["JawOpen"]`, case-insensitive, in addition to `aa`, `ih`, `ou`, `ee`, `oh`. Blink and other presets are unchanged. |
| `antiAlias.msaa` / `renderScale` | `8` (choose `1`, `2`, `4`, `8`; `1` disables MSAA) / `1.0` (clamped to `0.5–2.0`). |
| `antiAlias.followAppStyle` | `false` enforces `msaa`. With `true`, app styles `0/1/2/3` request `1/2/4/8` samples once a style is received. |

`ipcDelay.enabled` defaults to `true` (use the installed delay); `false` restores the stock 1 ms waits on next launch. Reapply `-Modules IpcDelay,ConfigTab -IpcDelayMs 8` to upgrade an older constant-only patch or retune it (specify your preferred integer `1–16` ms). Until upgraded, the old constant remains active and the switch is unavailable. IPC alone now also builds `VmmPatches.Runtime.dll`. `ConfigExitFix` remains IL-only.

### Custom motion

Copy [bone-motion.example.json](configs/bone-motion.example.json) to `<AppDir>\VmmPatches\bone-motion.json`. Replace `AccessoryPivot` with a unique, case-sensitive accessory transform name. Use only non-humanoid bones you intend to override. A missing or ambiguous bone skips the whole clip.

`model` matches `Vrm.Meta.Name` ignoring case; missing, `null`, `""` and `"*"` match any model with all named bones. `duration` is in seconds and `fps` is a positive integer. Their product must be a positive whole number of frames. Each track needs that many local `rotations` (`x,y,z,w` unit quaternions), optionally plus a closing sample. Optional `positions` and `scales` (`x,y,z`) must have the same length as `rotations`. These are absolute local values, not offsets. `LateUpdate` uses spherical interpolation for rotation and linear interpolation for position and scale, wrapping to the first sample unless a closing sample is supplied.

## Rollback and updates

Close both processes, then run:

```powershell
.\scripts\Restore-Backup.ps1 -AppDir $app
```

This restores `Assembly-CSharp.dll.vmm-patches.bak` and `VMagicMirrorConfig.dll.vmm-patches.bak` where present, verifies the hashes and removes `VmmPatches.Runtime.dll` and `ConfigApp\VmmPatches.ConfigUi.dll`. Backups and configuration remain. **`-RemoveConfig` deletes the entire `VmmPatches` directory**, including motion files and logs.

Only v5.3.0 has been tested. Do not mix third-party rewrites or reuse backups across versions. Restore **before** upgrading, then remove or archive the old `.vmm-patches.bak` files outside the installation. If a backup is missing or from another version, start over with a clean app copy. An unsupported IL layout can cause the patcher to stop rather than guess.

## Verification

The STA probe constructs the actual MainWindow in design mode without showing it, bypassing device initialization in the temporary HandTrackingViewModel. It selects the tab and exercises validation, save/reload, unknown fields and module availability. This is not a full application startup or a visual layout test.

```powershell
.\tests\Verify-Patches.ps1 -SourceAppDir $app
```

Use a pristine source. Only `VMagicMirror_Data\Managed` and `ConfigApp` are copied to a temporary directory. The suite checks installation, repeat hashes, configuration preservation, cancellation under the bundled .NET 8 host, runtime logic, IPC retuning and byte-exact rollback. The baseline `Unhandled: System.Threading.Tasks.TaskCanceledException` is expected; the patched probe must exit with zero errors. The temporary copy is removed even on failure. This is not a GPU, live-avatar or Spout visual test.

## Credits and license

The patch architecture, refactoring and verification were co-developed with **Gemini (Antigravity)**. Thanks to the upstream VMagicMirror and Mono.Cecil projects.

[MIT](LICENSE) covers this repository's code, not third-party software or models.
