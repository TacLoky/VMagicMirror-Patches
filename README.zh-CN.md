# VMagicMirror Patches — 骨骼动画、分部位防风、MSAA 与退出修复

[English](README.md)

面向 **Windows 版 VMagicMirror v5.3.0** 的非官方开源补丁工具。本项目与 [malaybaku/VMagicMirror](https://github.com/malaybaku/VMagicMirror) 没有关联，也未获得其官方背书。仓库只提供源码，在本地修改程序集，不分发应用程序、模型、Unity 或已编译的依赖项。

建议先在干净、可写的副本上使用，并保留一份未经修改的原版。修改或再分发前，请确认应用程序的许可条款。

## 功能模块

| PowerShell 模块名 | 功能 |
| --- | --- |
| `BoneMotion` | 在常规动画完成后，循环播放 VRM 1.0 指定饰品骨骼的局部变换。没有动作数据时不播放。 |
| `WindFilter` | 抵消指定 VRM 1.0 SpringBone 分支上的外部风力，保留头发等其他关节的风效。 |
| `JawResponse` | 为口型预设及指定自定义表情加入死区和幂函数曲线，不依赖骨骼动画模块。 |
| `AntiAlias` | 设置 URP 渲染倍率，为渲染管线、相机和 Spout 纹理设置硬件支持的 MSAA。高倍率会增加 GPU 和显存开销。 |
| `IpcDelay` | 默认将 Unity 端三处共享内存轮询等待从 1 毫秒改为 8 毫秒。较长的等待可以减少唤醒次数，但可能增加延迟。 |
| `ConfigExitFix` | 退出时，若设备轮询确实收到取消请求，则正常结束。其他异常仍走原有错误处理路径。 |
| `ConfigTab` | 在控制面板主窗口增加与首页同级的 **Patches** 选项卡。默认包含在 `All` 中，也可通过 `-Modules ConfigTab` 单独安装。 |

## 快速开始

需要 Windows PowerShell 5.1 或更高版本、带 `csc.exe` 的 .NET Framework 4.8，以及仓库和应用副本目录的写入权限。无需安装 Unity 或 .NET SDK。请先退出 **VMagicMirror** 和 **VMagicMirrorConfig**。

在仓库根目录打开 PowerShell，将示例路径替换为包含 `VMagicMirror_Data` 和 `ConfigApp` 的目录。

```powershell
$app = 'C:\Apps\VMagicMirror'
.\scripts\Apply-Patches.ps1 -AppDir $app
```

默认安装 `-Modules All`。如只需部分功能，请**改用**以下命令：

```powershell
.\scripts\Apply-Patches.ps1 -AppDir $app -Modules WindFilter,JawResponse,IpcDelay -IpcDelayMs 6
```

首次运行时，脚本从 NuGet 下载 [Mono.Cecil 0.11.6](https://www.nuget.org/packages/Mono.Cecil/0.11.6)，校验包的 SHA-256，并将 `lib/net40/Mono.Cecil.dll` 解压到 `.cache/`。离线使用时，可传入 `-CecilPath 'C:\Tools\Mono.Cecil.dll'`，或事先将可信的 DLL 放入 `.cache/`。补丁程序在 Windows .NET Framework 下编译和运行；只有所选模块需要时，才会引用目标应用的托管程序集编译运行时组件。

脚本只在首次修改时备份对应 DLL，替换前会检查改写后的 IL，并在写入后独立执行只读的 `--verify` 校验。重复安装相同模块不会叠加钩子。模块选择是**增量式**的：要移除某个模块，请先还原，再安装所需组合。保留 `.cache/` 可复用相同输入的编译结果。

## 配置

打开 VMagicMirror 控制面板主窗口 → **Patches**。**保存后完全退出并重启 VMagicMirror 生效**，不支持热重载。“重新加载”会放弃未保存的修改，“打开配置目录”可查看共用配置。界面跟随 Windows 界面语言（中文，其他语言显示英文）。未安装的模块不可操作。只安装选项卡不会修改 Unity 程序集。

- 在 `VmmPatches` 目录下浏览选择动作 JSON，或输入相对路径。内嵌的 `clips` 优先。防风排除骨骼前缀用英文逗号分隔。
- 下颌曲线预设的 `(deadzone, gamma)` 分别为默认 `(0.04, 1.6)`、线性 `(0, 1)`、柔和起始 `(0.08, 2)`；不改选项即可保留自定义数值。MSAA 可选 `1/2/4/8`，RenderScale 范围 `0.5–2`（用英文小数点），仍遵循 `followAppStyle`。
- 保存保留其他字段；文件不可读、JSON 无效或已被外部修改时拒绝覆盖，请修复后重新加载。保留完整的 v5.3.0 `ConfigApp` 目录：安装脚本用 Framework `csc.exe` 引用其中自带的 .NET 8 WPF、System.Text.Json 和 System.Reflection.Metadata 程序集，按需编译 `VmmPatches.ConfigUi.dll`。主窗口显式加载此 DLL，不改 BAML 或依赖清单。若未出现选项卡，可查看 `ConfigApp\ConfigTab.log`。

编辑 `<AppDir>\VmmPatches\vmm-patches.json` 后重启应用。安装脚本仅在文件不存在时复制[示例配置](configs/vmm-patches.example.json)。配置缺失或无法读取时使用默认值。每个运行时模块都有 `enabled` 开关，默认为 `true`；开关不能安装尚未注入的钩子。

| 配置项 | 默认值和含义 |
| --- | --- |
| `logging` | `false`。开启后将诊断信息写入 `VmmPatches\runtime.log`。 |
| `boneMotion.clips` | `[]`。内嵌动作对象列表，按顺序播放第一个有效且匹配的动作。 |
| `boneMotion.file` | `"bone-motion.json"`。相对于 `VmmPatches` 的单个动作文件，仅在 `clips` 为空时读取。 |
| `windFilter.modelNames` | `[]` 表示所有模型；非空时按 VRM 元数据名称匹配，不区分大小写。 |
| `windFilter.excludeBonePrefixes` | `["breast_"]`。从当前关节向上检查至模型根节点，按名称前缀匹配，不区分大小写。空列表表示不排除任何关节。 |
| `jawResponse.deadzone` / `gamma` | `0.04` / `1.6`。输入 `x` 时输出 `clamp01((x-deadzone)/(1-deadzone)) ^ gamma`。范围为 `0 ≤ deadzone < 1`、`gamma > 0`。 |
| `jawResponse.customExpressions` | `["JawOpen"]`，不区分大小写。另包含 `aa`、`ih`、`ou`、`ee`、`oh` 五种口型预设，眨眼等其他预设不变。 |
| `antiAlias.msaa` / `renderScale` | `8`（支持 `1`、`2`、`4`、`8`，`1` 表示关闭 MSAA）/ `1.0`（限制在 `0.5–2.0`）。 |
| `antiAlias.followAppStyle` | `false` 时强制使用 `msaa`。设为 `true` 后，收到应用样式 `0/1/2/3` 时分别请求 `1/2/4/8` 倍采样。 |

`ipcDelay.enabled` 默认为 `true`（采用安装时的延迟），设为 `false` 后下次启动恢复原版 1 毫秒等待。旧版常量补丁升级或重新调节延迟时，执行 `-Modules IpcDelay,ConfigTab -IpcDelayMs 8`，请指定希望使用的 `1–16` 毫秒整数。升级前仍使用旧常量，开关不可用。现在单独安装 IPC 也会编译 `VmmPatches.Runtime.dll`。`ConfigExitFix` 仍只修改 IL。

### 自定义骨骼动画

将 [bone-motion.example.json](configs/bone-motion.example.json) 复制为 `<AppDir>\VmmPatches\bone-motion.json`。将 `AccessoryPivot` 改成唯一的饰品变换节点名，区分大小写。仅指定希望覆盖的非人形骨骼。若任一骨骼找不到或重名，整个动作会被跳过。

`model` 按 `Vrm.Meta.Name` 匹配，不区分大小写；省略、`null`、`""` 或 `"*"` 均可匹配包含全部指定骨骼的模型。`duration` 单位为秒，`fps` 为正整数，两者乘积必须为正整数帧数。每条轨道的局部 `rotations`（`x,y,z,w` 单位四元数）应包含相应帧数的样本，可额外添加一帧闭合样本。可选的 `positions` 和 `scales`（`x,y,z`）长度须与 `rotations` 一致。所有值均为局部绝对值而非偏移量。`LateUpdate` 对旋转使用球面插值，对位置和缩放使用线性插值；未提供闭合帧时，从最后一帧插值回首帧。

## 还原与升级

关闭两个进程后执行：

```powershell
.\scripts\Restore-Backup.ps1 -AppDir $app
```

脚本从现有的 `Assembly-CSharp.dll.vmm-patches.bak` 和 `VMagicMirrorConfig.dll.vmm-patches.bak` 还原文件、核对哈希，并移除 `VmmPatches.Runtime.dll` 和 `ConfigApp\VmmPatches.ConfigUi.dll`。默认保留备份及配置。**`-RemoveConfig` 会删除整个 `VmmPatches` 目录**，包括动作文件和日志。

仅验证过 v5.3.0。请勿混用第三方程序集修改，也不要跨版本复用备份。**升级前先还原**，再删除旧的 `.vmm-patches.bak` 文件或移至安装目录之外归档。备份丢失或版本不符时，请从干净的应用副本重新开始。遇到不支持的 IL 结构时，工具可能停止操作，而不会猜测注入位置。

## 验证

STA 探针在设计模式下构造真实主窗口，不显示窗口，只在临时副本的 HandTrackingViewModel 中绕过设备初始化。测试会选中标签，检查输入校验、保存重读、未知字段及模块可用性，不等同于完整启动或可视布局检查。

```powershell
.\tests\Verify-Patches.ps1 -SourceAppDir $app
```

请提供未打补丁的原版。测试仅复制 `VMagicMirror_Data\Managed` 和 `ConfigApp` 到临时目录，检查安装、重复安装哈希、配置保留、内置 .NET 8 宿主下的取消行为、运行时逻辑、IPC 延迟调整和逐字节还原。原版出现 `Unhandled: System.Threading.Tasks.TaskCanceledException` 是预期结果，修复后的探针必须以零错误退出。即使测试失败也会删除临时副本。测试不包含 GPU、实时模型或 Spout 画面验证。

## 致谢与许可

补丁架构、重构和验证工作由本项目与 **Gemini (Antigravity)** 共同完成。感谢上游 VMagicMirror 和 Mono.Cecil 项目。

[MIT 许可证](LICENSE) 适用于本仓库代码，不涵盖第三方软件或模型。
