# Changelog

本文件记录 `com.vrc.sps-socket-tug` 的所有显著变更。
格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)，版本号遵循 [SemVer](https://semver.org/lang/zh-CN)。

分组约定：

- **Added** — 代码里真的能用、并且会产出可见结果的东西；
- **Verified** — 有可复现的验证手段与已通过的断言；
- **Experimental** — 已落地但能力受限 / 需要显式开启 / 只完成一半的子系统；
- **Planned** — 设计文档里有、代码里没有。

---

## [1.3.3] — 修复手动牵引触发半径轮盘、支持场景 MA Menu Item 目标安装 & 移除右键菜单消除卡顿

### Fixed

- **修复手动牵引时无法触发半径调节轮盘的问题**：
  - [TugAnimatorGenerator.cs] 移除 `BuildPlugFitLayer` 残留的 `SetInterruptible(Source, orderedInterruption = false)`，避免 `onAttach` 与 `onManual` 同时成立时逐帧互相打断导致 `Tug/PlugFit` 死锁在 `Idle`；并统一对 `systemToggleParameter` / `wrapWheelParameter` 做 `.Trim()` 保持菜单与动画机参数名一致。
- **消除在场景 / Hierarchy 右键模型时的编辑器卡顿**：
  - [SpsSocketTugMenu.cs] [SpsTugQuickSetup.cs] 彻底移除所有 `GameObject/SPS Socket Tug/...` 右键菜单项及其验证器（原先每次右键都会递归调用 `GetComponentInChildren<SkinnedMeshRenderer>()` 遍历模型层级）。

### Added

- **MA 目标菜单支持直接选择场景中带有 `MA Menu Item` 的物体**：
  - [SpsSocketTugComponent.cs] [SpsSocketTugEditor.MenuTab.cs] [ModularAvatarMenuAdapter.cs] 将「MA 目标菜单」升级为同时支持拖入场景中带有 `MA Menu Item` 的物体（并新增「选择...」下拉快速定位 Avatar 内所有 `MA Menu Item` 物体）及原有 `VRCExpressionsMenu` 资产；构建时非破坏性地安装到该物体对应的菜单位置，并完全忽略目标 `MA Menu Item` 原本写好的设置。
- **Tools 菜单新增快速创建入口**：
  - [SpsSocketTugMenu.cs] 新增 `Tools/SPS Socket Tug/创建 SPS Tug`，一键创建名称为 `SPS Tug` 且自动挂载并自动连线 `SpsSocketTugComponent` 的物体（若当前选中场景物体则创建为其子物体，支持一键 Undo）。

---

## [1.3.2] — 修复 Write Defaults (WD-On/Off) 动画无法运行 & 回退 1.3.0 粘滞感状态机改动至 v1.2.1

### Fixed

- **修复 WD-Off 角色在 VRCFury `FixWriteDefaults = Auto / ForceOff` 下牵引动画完全无法运行的问题**：
  - 根因：`v1.3.1` 引入的 `ResolveWriteDefaults` 在构建早期将 `Tug/*` 状态提前写成 `writeDefaultValues = false`，导致 VRCFury `FixWriteDefaultsService.RecordAllDefaults`（仅扫描 `writeDefaultValues == true` 状态）跳过记录本插件属性的静息默认值；同时为 `Tug/ManualReset` 挂载的 0 曲线空 Clip 拦截了 VRCFury `FixEmptyMotionService`（仅替换 `motion == null`），导致 WD-Off 状态机异常。
  - 修复：移除提前改写 WD 的启发式逻辑，所有生成的 `Tug/*` 状态统一以 `writeDefaultValues = true` 输出、`Tug/ManualReset` 保持 `motion = null`，且所有变形层（`Tug/Pull`、`Tug/Dynamic`、`Tug/PlugFit`、`Tug/Tilt*`）各状态均完整覆盖同一套动画曲线，确保由 VRCFury 管线自动完成 WD-On 与 WD-Off 双模式兼容。
- **回退 `v1.3.0` 粘滞感修复轮的牵引状态机改动至 `v1.2.1` 稳定行为**：
  - 还原 `BuildPullLayer` 中 `InternalDrag` 推回速度阈值（`max(0.01, triggerVel * 0.75)`）与统一过渡时长（`internalDragBlendDuration`）、恢复常规状态转换（移除导致中段异常抢占抖动的 `SourceThenDestination` / `orderedInterruption = false`）与 `0.02s` 脱钩过渡；
  - 还原 `BuildDynamicLayer`（移除 `SnapFreeze` 静默分支，仅保留手动摆拍冻结 `ManualFreeze`）及 `WriteSnapPose` / `WriteSnapBlendShapeExtras` 平滑关键帧曲线；
  - 从 Inspector「牵引设置」页移除 `internalDragReleaseDuration` 滑条（字段保留 `[HideInInspector]` 兼容旧场景与 `.spstug` 预设），保留 `v1.3.1` 的 UI 字体修复、扁平新图标、四语菜单与工程加固。

---

## [1.3.1] — 修复 UI 文字消失、工程健壮性加固、WD-Off 安全、菜单四语本地化与扁平图标重绘

### Fixed

- **修复 Unity 2022.3 UI Toolkit 面板文字全部消失的问题**：
  - 根因：`v1.3.0` 的 `SpsTugUIBind.ApplyLanguageFont` 通过 `Font.CreateDynamicFontFromOSFont` + `FontDefinition.FromFont` 覆写了根节点 `unityFontDefinition`，但 Unity 2022.3 UI Toolkit 底层为 TextCore SDF 渲染，无法从运行时动态 OS `Font` 提取字形数据，导致生成 0 字形空图集并屏蔽默认回退链；
  - 修复：移除该动态 OS 字体覆写并显式恢复 Unity 原生编辑器字体链（保留 USS 中 `-unity-font-style: normal` 排版优化），确保中/日/英/韩四语文字与符号稳定渲染。
- **VPM 依赖契约与缺包编译安全（P0-1）**：
  - 在 `package.json` 的 `vpmDependencies` 补齐 `"com.vrcfury.vrcfury": ">=1.0.0"`；
  - 移除 `Vrc.SpsSocketTug.Editor.asmdef` 对内部 `VRCFury` 程序集的冗余硬引用及未使用的 `SPS_TUG_HAS_LILTOON` / `SPS_TUG_HAS_POIYOMI` 宏定义；
  - 所有 `com.vrcfury.api` 调用（`VrcFuryBridge.cs`、`SpsTugQuickSetup.cs`、`SpsTugValidator.cs`）均受 `#if SPS_TUG_HAS_VRCFURY` 保护，缺失 VRCFury 时工程仍可 0 报错编译并输出清晰诊断指引。
- **生产 Editor 程序集隔离集成测试（P0-2）**：
  - 将 `Editor/Tests/` 下 12 个集成测试与批处理文件迁入独立测试程序集 `Editor/Tests/Integration/Vrc.SpsSocketTug.Editor.IntegrationTests.asmdef`（`UNITY_INCLUDE_TESTS` + `SPS_TUG_HAS_VRCFURY`，`autoReferenced: false`），确保普通用户的 `Vrc.SpsSocketTug.Editor.dll` 零测试类残留。
- **游戏内菜单四语言本地化（P1-2）**：
  - `VrcFuryBridge` 生成的开关、半径调节、手动牵引、复位按钮及默认子菜单名称全部经由 `SpsTugL10n` 随当前语言自动本地化（中 / 日 / 英 / 韩），同时完整保留用户自定义子菜单名。
- **Write Defaults（WD-Off）自动适配与安全保护（P1-4）**：
  - `TugAnimatorGenerator` 不再硬编码 `writeDefaultValues = true`，改为自动检测目标 Avatar 现有 FX 控制器的 WD 约定并在 WD-Off 模式下为 `Tug/ManualReset` 挂载安全空帧缓冲 Clip；新增 EditMode 单元测试覆盖 WD-Off 自动检测与四语菜单生成。

### Changed & Refactored

- **反射适配器加固与 Modular Avatar 公开 API 直连（P1-3）**：
  - 新增 `VrcFuryReflectionAdapter.cs` 集中托管全部 VRCFury 内部字段反射，附带 Schema 校验与包含已安装 VRCFury 版本号的结构化告警日志；
  - 新增 `ModularAvatarMenuAdapter.cs`，在检测到 `SPS_TUG_HAS_MA` 时直接调用 Modular Avatar 公开强类型 API（零反射），继续保留 `ModularAvatarParameters` 同步注册防裁剪机制。
- **Path A 着色器缓存路径整理与按需清理（P2-1）**：
  - 将缓存目录迁至 `Assets/Generated/SpsSocketTugCache/`，移除 `[InitializeOnLoad]` 启动期磁盘扫描，改为构建期按需清理旧格式缓存（兼容旧路径清理），并在 Inspector「变形模式」页新增「清理着色器缓存」按钮。
- **代码卫生与 Inspector 拆分（P2-2）**：
  - 删除 `VrcFuryBridge.cs` 死方法 `ResolveVrcFuryOwner` 及孤立注释，清理 `PathA_GpuTessellationBackend.cs` 内部协作注释，标注 `SpsSocketTugComponent.cs` 6 个待 v2.0.0 移除的弃用序列化字段；
  - 将 2,700 行 `SpsSocketTugEditor.cs` 拆分为 10 个职责清晰的 partial 文件（每文件均在 176~437 行）。
- **重绘全部 5 枚游戏内轮盘菜单图标**：
  - 重做 `Menu` / `Toggle` / `Radius` / `ManualPull` / `Reset` 矢量图标为「透明底 + 深炭灰实心圆底（`#2F3640`）+ 纯白粗实心扁平图形与负空间镂空」风格，高对比度无发光，保留原有 `.meta` GUID。
- **仓库规范与 CI/CD（P1-1 & P2-3）**：
  - 删除仓库根目录重复 `package.json`，同步更新根 `README.md` 与 `.gitignore`；
  - 新增 `.github/workflows/validate-and-release.yml` 自动校验 `package.json` 架构与版本一致性、全包 `.meta` 完整性与 GUID 唯一性，并在推送 `v*` Tag 时自动打包上传 VPM `.zip`。

---

## [1.3.0] — 吸附口径限定、中速归位零滞涩、粘连内推缓动与全局 UI/术语升级

### Fixed

- **半径调节轮盘仅在 SPS 吸附触发时生效**：
  - [TugAnimatorGenerator.cs] 利用 VRCFury SPS 未吸附恒定输出 `100`、吸附后落入 `< 1.0` 的真实深度语义，将 `Tug/PlugFit` 升级为 `Idle`（归零）⇄ `Attached`（轮盘控制）双态状态机（宽迟滞阈值 `10 / 50` 零抖动）；未吸附时保持 0%，SPS 吸附触发或开启手动摆拍时平滑生效，脱离吸附后自动平滑归零。
- **彻底消除中等速度越过脱钩极限时的归位滞涩感**：
  - 根因：`Latched ⇄ InternalDrag` / `Latched ⇄ Wrap` 状态过渡默认未开启抢占（`TransitionInterruptionSource.None`），中速拔出时易在过渡中途越过极限环而被阻塞；叠加 20ms 脱钩切换、`SnapBounce` 首帧平缓切线平台与路径 A 平滑速度尾流；
  - 修复：所有非回弹过渡启用 `SourceThenDestination` / `Source` 即时抢占；`→ SnapBounce` 排首位且 0s 瞬切（起止同为 100% 无跳变）；`WriteSnapPose` 与联动形态键改用干脆初速度弹性切线；路径 A `Tug/Dynamic` 越过极限后自动进入 `SnapFreeze` 静默速度尾流。

### Added

- **粘连态向内推回缓动（`internalDragReleaseDuration`，默认 0.35s）**：
  - 在粘连状态向内推回时不再僵硬紧跟内推，而是以柔和的粘滞缓动回落（可调 `0.05s ~ 0.80s`，支持 `.spstug` 预设保存）；同时过渡支持 `SourceThenDestination` 抢占，反向再拉出或越过脱钩极限时均 0 延迟响应，绝不引入归位滞涩。
- **「牵引设置」页全模块可折叠**：
  - 阶段与曲线示意图、牵引范围与形状、联动形态键、粘连/速度与回弹、进阶设置全部升级为可收折卡片并持久化折叠状态。

### Changed

- **全局术语与 UI 排版优化**：
  - 全面将口语化的「拉扯」替换为更专业自然的「牵引」（如「牵引设置」「牵引开关」「手动牵引」「牵引复位」）；
  - 按当前语言为整棵 UI 树绑定单一系统字体（简体中文统一微软雅黑 UI / 日文 Yu Gothic UI / 韩文 Malgun Gothic）并统一去除不均的伪粗体，彻底解决 Windows 下同一行汉字部分加粗、部分偏细的问题；
  - 大幅精简界面内的长段说明小字（完整保留所有滑条与开关的悬停 Tooltip），并彻底移除「遮罩绘制规范」窗口与菜单入口。

---

## [1.2.1] — 内置粗线无底框 SVG 轮盘菜单图标 & 修复测试程序集 `VRC` 命名空间编译报错

### Added

- **全套 5 枚游戏内轮盘菜单专用图标（纯白粗线 + 冰蓝发光点缀，无圆形底框，全透明 256×256 PNG）**：
  - 使用手写 SVG 矢量绘制并无损双底 Alpha 抠图导出，源码归档于 `Editor/Resources/MenuIcons/SvgSource~/`，运行时图标位于 `Editor/Resources/MenuIcons/`（无压缩透明通道）：
    - `SpsTug_Icon_Menu.png`（`SPS 拉扯` 子菜单）：向外拉出的皮肤弹性漏斗曲面 + 冰蓝牵引箭头；
    - `SpsTug_Icon_Toggle.png`（`拉扯开关`）：粗线电源环 + 冰蓝发光开关竖杠；
    - `SpsTug_Icon_Radius.png`（`半径调节`）：中心开口圆环 + 虚线小口径基准 + 四向扩张箭头；
    - `SpsTug_Icon_ManualPull.png`（`手动拉扯`）：270° 发光进度轮盘滑块 + 中心弹性拉扯波峰与上拉箭头；
    - `SpsTug_Icon_Reset.png`（`拉扯复位`）：粗线逆时针回零箭头 + 中心冰蓝归零原点；
  - [VrcFuryBridge.cs] 自动加载并绑定所有 5 个菜单控件图标（兼容 Modular Avatar 与 VRCFury 菜单系统）。

### Fixed

- **修复其他工程安装 `v1.2.0` 时 `TugAnimatorGeneratorTests.cs` 报 `CS0246: The type or namespace name 'VRC' could not be found` 的编译错误**：
  - [Vrc.SpsSocketTug.Editor.Tests.asmdef] 补齐 `VRC.SDKBase`、`VRC.SDK3A` 程序集引用以及 `overrideReferences: true` 所需的 `VRCSDKBase.dll`、`VRCSDK3A.dll` 预编译引用，独立三程序集严格编译 0 警告通过。

---

## [1.2.0] — 内部抽拔强粘连与手动摆拍轮盘（含 SPS 屏蔽与零位复位按钮）

### Added

- **内部抽拔强粘连（`InternalDrag` 锁持手感，全三路径支持）**：
  - 当 Plug 已经插入深处（例如 80% 深度、尚未退到起拉位置）时，只要开始往外拔（速度超过 `internalDragTriggerVelocity`），立即触发拉扯并持续锁持（默认保持 75% 拉扯幅度），中途停顿也不会回落；
  - 仅在重新往内推回（速度低于反向释放阈值）、继续拔出拉穿脱钩极限环触发 `SnapBounce` 回弹、或关闭总开关时释放；继续向外拔近极限时平滑攀升至 100%；
  - 在「拉扯设置」页提供中/日/英/韩四语调节项：**启用开关 / 内部拉扯保持幅度 / 外拔触发灵敏度 / 拉出与推回过渡耗时**，支持 `.spstug` 预设导出导入；自动为速度参数开启 VRCFury 速度平滑防抖。
- **手动摆拍拉扯轮盘 + 一键零位复位按钮（`ManualPose` & `Tug/ManualReset`）**：
  - 在「菜单与适配」页新增 **手动摆拍拉扯轮盘**，游戏内自动生成 `手动拉扯`（0~100% Float 轮盘，8 bits，`saved = false`）与 `拉扯复位`（Local-Only Bool 按钮，**0 bit 同步开销**）；
  - 轮盘 > 0% 时立即锁定当前拉扯姿势（同步驱动主拉伸与所有联动形态键，路径 A 自动进入 `ManualFreeze` 冻结态）并**完全屏蔽 SPS 自动触发**，方便定格摆拍；
  - 轮盘归零或按下「拉扯复位」按钮（经 `VRCAvatarParameterDriver` 本地即时置 0 并同步）后立刻解除屏蔽并恢复 SPS 触发；
  - 新增 `InternalDrag` / `ManualPose` / `Tug/ManualReset` 单元测试与端到端集成测试覆盖。

---

## [1.1.2] — 修复预细分网格覆盖与第三方孤立 Mesh 的 GPU 顶点步长崩溃

### Fixed

- **修复 `SkinnedMeshRenderer: Rendering stopped because the data for mesh ... does not match the expected mesh data size and vertex stride` / `CopyBuffer()` 报错导致网格消失**：
  - [SpsTugPreSubdivideUtil.cs] 废弃对已加载 GPU 缓冲的 `Mesh` 资产调用 `EditorUtility.CopySerialized`（顶点数变化后会遗留旧 DX11 顶点缓冲与蒙皮 `ComputeBuffer` 导致停渲）；改为先解绑 `SkinnedMeshRenderer.sharedMesh`、删除旧资产后以 `AssetDatabase.CreateAsset` 写入全新网格资产并重新绑定，同时无损保留渲染器上已设置的形态键权重，并统一资产名与文件名消除导入告警；
  - [ConformalMeshSubdivider.cs] 在写回细分拓扑前执行 `mesh.Clear(false)` 彻底重置顶点流布局，按实际维度（2D / 3D / 4D）保真插值 UV0~UV7、完整恢复 `bindposes` 并调用 `UploadMeshData(false)`，兼容第三方形态键修复插件（如 Avatar Blink Fix 等）导出的孤立 `.asset` 网格；
  - 新增 `PreSubdivideAssetOverwriteTests` 回归测试覆盖孤立蒙皮网格的二次不同顶点数覆盖流程。

---

## [1.1.1] — 半径调节轮盘彻底精简为「纯单形态键绑定」

### Changed

- **重构「半径调节轮盘」模块（`Tug/PlugFit` + Inspector「菜单与适配」）**：
  - 彻底移除多余的「同步按粗细缩放拉扯幅度」、「最细时保留幅度」以及「仅在插入/拔出时自动张开（预张开）」逻辑与 UI 控件；
  - 现在开启轮盘后仅生成纯粹的单状态 `Override` 层与 1D BlendTree：游戏内转动 0~100% 轮盘直接、独立地控制选中的单个形态键权重（`0% ~ 满格最大权重`），完全不干涉 `Tug/Pull` 拉扯逻辑与 `Tug/Dynamic` 参数透传；
  - 面板精简为 4 项：**启用开关 / 绑定形态键 / 轮盘默认刻度 / 满格最大权重**；同步清理拔出阶段示意图与 Scene 视图中的「预张开」标记。

---

## [1.1.0] — 独立脱钩极限滑条、丝滑形态键滑杆、四语言适配与菜单精简

### Added

- **独立「脱钩极限位置（红色圆环）」手动滑条（`geometry.snapReleaseDepth`）**：
  - 将「最大拉长距离（`maxPullDistance`）」与「脱钩弹回极限位置（`snapReleaseDepth`）」彻底解耦，同步贯通 CPU 变形公式、HLSL（Standalone / lilToon / Poiyomi `_ReleaseDepth`）、Path A / B / C 后端、FX 动画状态机与 Scene 3D 红色极限环；
  - 拔出到达 `snapReleaseDepth` 时变形恰好达到 100%，超过瞬间立即触发 `Latched -> SnapBounce` 弹回，彻底消除过去「起拉为负值时形变提前拉满却未到脱钩阈值导致不回弹」的死区问题；
  - `.spstug` 预设导入完全兼容 v1.0.0 旧预设文件。
- **中日英韩四语言界面适配（`SpsTugL10n`）**：
  - 支持 **简体中文 / 日本語 / English / 한국어** 四种语言，Inspector 顶部内置一键切换药丸（`中 / 日 / EN / 한`），自动记忆于 `EditorPrefs` 并同步刷新遮罩绘制规范窗口、形态键选择器与 Scene 3D 刻度标签。

### Changed & Improved

- **页签名称优化**：「拉扯手感」更名为 **「拉扯设置」**（及其日/英/韩对应译文）；移除「拔出阶段示意图」中多余的红色「弹回」标记与图例项。
- **彻底解决联动形态键滑杆拖动滞涩感**：
  - 为 `SpsTugScenePreview` 新增零重建快速求值路径 `ReevaluateDeformationOnly()`，滑杆连续拖动时不再销毁重建蒙皮矩阵、边集合与形态键顶点缓冲；
  - 为联动形态键列表增加结构签名缓存与就地数值更新，彻底消除拖动期间重建滑杆 DOM 造成的卡顿与跟手延迟。
- **清理冗余菜单栏选项**：
  - 移除 `QuickStart 使用指南`、`自动填充选中组件`、`检查场景内组件状态`，并将开发期测试菜单项收归 `#if SPS_TUG_DEV_MENU` 编译宏控制，顶部 `Tools/SPS Socket Tug/` 仅保留精简实用的 `遮罩绘制规范...`、`导出预设 (.spstug)...`、`导入预设 (.spstug)...`。

### Fixed

- **升级兼容性修复（lilToon 同源细分缓存）**：`LilToonTessShaderGenerator` 改为直接 `#include` 包内 `SpsTugLilToonDeform.hlsl`，并在编辑器加载时自动清理旧版本缺少 `_ReleaseDepth` 的缓存子目录，防止从 v1.0.0 升级后出现 DX11 着色器编译报错。

---

## [1.0.0] — UI/UX 全面重构、Poiyomi 同源适配与游戏内控制升级

### Added

- **全新 UI Toolkit 现代化 Inspector（`SpsSocketTugEditor` + `SpsTugEditor.uss`）**：
  - 顶部 Hero 状态横幅（版本徽章、实时就绪/提示/报错状态灯、当前生效引擎摘要）与紧凑一键修复提示条；
  - 四大直白清晰页签：**基础设置** / **拉扯手感** / **菜单与适配** / **变形模式**，精简选项命名与文字密度，自动适配 Unity 深色/浅色主题；
  - **Painter2D 实时可视化图解**：拔出阶段示意图与拉扯形状/回弹波形图；
  - **模型预设导出 / 导入（`.spstug`）**：支持跨工程无损打包遮罩与全部参数（移除内置快捷手感预设按钮）；
  - **可搜索形态键选择器（`SpsBlendShapePickerPopup`）**：支持 700+ 形态键瞬时过滤与当前权重显示；
  - **跟随拉扯的形态键升级**：整合至「拉扯手感」页签，支持每条形态键独立设置「开始(mm) → 满值(mm)」生效拉出距离区间（分段线性 BlendTree 精确还原，零额外层开销），替代生硬的数学径向收口。
- **Poiyomi 着色器同源 GPU 硬件曲面细分适配（`PoiyomiTessShaderGenerator` + `SpsTugPoiyomiTess.hlsl`）**：
  - 同时兼容 Poiyomi 9.x / 10.x 解锁版与 Thry 锁定版着色器，保留 100% 原生光照、MatCap、阴影与描边（支持 `Outline` / `OutlineTwo` / `ShadowCaster` 同步变形）；
  - 仅在遮罩过渡带（`4m(1-m)`）动态细分，外圈边界水密密封，静止时细分倍率恒为 1x 零开销；
  - 已通过真实 DX11 渲染编译验证（Locked 9.3 / Locked 10.0 / Unlocked 9.3 / Unlocked 10.0 全 Pass 0 报错）。
- **游戏内总开关 + Plug 粗细适配轮盘 + Modular Avatar 菜单无缝集成**：
  - 新增**游戏内总开关**（1 bit Bool，默认 `SPS_Tug_Enable`），关闭后整套拉扯变形与联动形态键立即归零；同时支持在编辑器中禁用组件跳过构建；
  - 重写 **Plug 粗细适配轮盘**（8 bits Float，默认 `SPS_Tug_PlugFit`）：彻底替换原无效的 `Additive` 混合层，改用标准 `Override` 层驱动口径适配形态键，并同步按粗细缩放皮肤拉扯幅度（Path A 直接覆盖 Shader Plug 半径，Path B/C 使用 2D 混合树按粗细缩放）；
  - **无缝适配 Modular Avatar 菜单系统**：自动注册 Global 参数，置于 `MA Menu Group` / `MA Menu Item` 下自动并入父级菜单，否则通过 `MA Menu Installer` 自动安装（支持拖入目标子菜单，未装 MA 时自动回退 VRCFury 菜单）。
- **可视化「遮罩绘制规范」窗口（`SpsMaskGuideWindow`）**：
  - 移除效果欠佳的自动遮罩烘焙器，改为提供清晰的 UV0 黑白灰度 / RGBA 四通道绘制规范、渐变示意与一键优化导入设置。
- **真数学所见即所得 Scene 实时预览（`SpsTugScenePreview`）**：
  - 采用与构建期一致的 `SpsTugDeformationMath.Evaluate` 公式与材质槽过滤；
  - 「细分网格」预览开关按当前细分设置（阶数/倍率 + Phong）实时细分并显示加密后的拉伸线框；
  - 实时叠加采样所有指向目标网格的「跟随拉扯的形态键」，并附 3D 距离标尺。
- **形态键 / 动骨通用「提前预细分网格」工具（`SpsTugPreSubdivideUtil`）**：
  - 在「变形模式」页签新增手动触发的「提前生成细分网格」与「还原原始网格」按钮；
  - 提前一次性生成并保存无裂缝红绿共形细分网格资产（支持按选定材质槽局部细分，保留全部原生形态键、蒙皮权重与原始平滑法线），彻底消除多形态键角色在上传构建期的细分耗时，形态键与动骨模式均可直接享用高密网格。
- **便携式模型预设导出 / 导入（`.spstug` 单文件格式，`SpsTugPresetUtil`）**：
  - 支持将全部可移植参数（手感曲线、联动形态键及触发区间、总开关、Plug 粗细轮盘、变形模式设置）与无损 PNG 遮罩贴图打包为单个 `.spstug` 文件，便于跨工程向他人分发模型预设；
  - 导入时自动将遮罩解包至 `Assets/SpsTugPresets/` 并配置为线性/无压缩/无 Mipmap，保留目标角色本地的 Socket 与 Mesh 引用，支持 Ctrl+Z 撤销；
  - 在 Inspector「基础设置 → 快捷手感预设与分发」与顶部菜单 `Tools/SPS Socket Tug/` 均提供快捷入口。
- **自动化测试补强**：
  - 新增 `SpsTugPoiyomiAdapterTest`（端到端验证 Locked & Unlocked Poiyomi 同源细分生成与编译）；
  - 升级 `SpsTugWrapTest` 与 EditMode 单元测试（验证总开关门控、Override 层轮盘、2D 粗细缩放、MA/VRCFury 菜单合并与 Poiyomi 路由）。

### Removed / Changed

- **保留模型原始平滑法线**：移除 Path B 变形网格 `deltaNormals` 重算与 Path A 几何法线重构，彻底避免二次元角色嘴部/面部变形产生异常阴影；
- 移除自动遮罩烘焙器（`QuickRingMaskBakerWindow` / `SpsTugMaskBakerUtil`）及未实现的死字段（`targetTrackingMode`、`meshIsolationMode`），隐藏数学径向收口（默认 `0`）；
- 精简整理顶部菜单，将开发期测试入口归类至 `Tools/SPS Socket Tug/开发者测试 (Dev)/`。

### Fixed

- **修复 GPU 曲面细分模式下蒙皮网格拉扯方向错位**：Unity 渲染带骨骼的 `SkinnedMeshRenderer` 时，Shader 内 `unity_ObjectToWorld` 实际对应 `rootBone`（如 Hips）而非 `renderer.transform`（如带 -90° X 旋转的 Body）。构建期已将 `_SocketLocalOrigin` 与 `_SocketLocalAxis` 换算至 `rootBone` 局部空间，确保 lilToon / Poiyomi / 独立细分着色器的拉扯方向与世界坐标 100% 一致；
- **修复游戏内生成菜单控件不可用与轮盘失效**：
  - 走 Modular Avatar 菜单安装时同步挂载 `ModularAvatarParameters`，避免 MA 的 `FixupExpressionsMenuPass` 在 VRCFury 合并参数前清空开关与轮盘的参数名；
  - 废弃对 BlendShape 无效的 `AnimatorLayerBlendingMode.Additive`，改用标准 `Override` 层，并修复 `RadialPuppet` 缺失 `subParameters[0]` 导致的 Gesture Manager 越界异常。

---

## [0.9.0] — 首个发布版本

### Added

#### 只细分「过渡带」+ 预览可视化

- 路径 A / 路径 B 的细分范围改为**带通 `4m(1-m)`**：`m=1`（完全变形、整体平移）与 `m=0`（完全不动）
  都不再细分，只有 `0<m<1` 的衰减带才加密——面数与显存显著下降，棱角本来就只出现在过渡带。
- Scene 预览新增开关 **「显示细分过渡带（只画 0<m<1 的区域）」**，**默认关闭**（只画线框，不改任何资产）。

#### 包裹与修正形态键（Wrap & Correction BlendShapes）

- **拔出前自动包裹**：选一个「张嘴」类形态键，深度越过 `preTugLeadDepth`（默认 -0.02，早于牵引起始 -0.015）
  时用 `preTugBlendDuration` 平滑推到目标权重；崩开回弹时自动释放，回插时收回。
- **手动追加包裹**：勾选后自动生成 0~1 径向菜单参数（默认 `SPS_Tug_Wrap`）+ 菜单项，
  以 **Additive 叠加层**追加到自动包裹之上（轮盘=0 时完全不影响），拉满额外加 `wrapWheelMaxWeight`。
- **tug 期间自动驱动的修正形态键**：任意条目（可指定不同渲染器、目标权重、回弹时是否保持），
  用于嘴唇形状修正等。
- Inspector 新增折叠面板「高级 · 包裹与修正形态键」。

#### 修复

- **Inspector 布局崩溃**：新增折叠面板时 `BeginVertical/EndVertical` 未配平，触发
  `GUI Error: Invalid GUILayout state` 并只画出半个面板；已修复。
- **Scene 预览在域重载期 `NullReferenceException`**（`EditorStyles.miniBoldLabel` 未初始化）：
  改为懒创建 + `OnEnable` try/catch。
- **Socket 类型查找缓存**：不再缓存「查不到」的 null 结果（VRCFury 程序集未加载时会导致整会话找不到 Socket）；
  `targetSpsSocket` 额外向上下各找一层。

#### 按用户实测反馈补的两项

- **材质槽 / Submesh 可选**：Inspector「架构与遮罩模式」里新增 `自动识别材质槽` 开关与**带材质名+面数的下拉**。
  关闭自动后可从 `[0] 材质A（N 面）`、`[1] 材质B（M 面）` 里直接选；
  路径 A 按该 Submesh 切分，**路径 B 现在也只对该 Submesh 的顶点烘焙形态键**（避免两个槽共享 UV 时互相带动）。
- **遮罩烘焙器支持「来源灰度遮罩」**：在烘焙窗口顶部拖入你现有的灰度遮罩后：
  - 按网格 UV0 采样这张图决定权重与范围，不再用 Socket 径向距离去猜；
  - R = 灰度；G/B 用与运行时相同的 `smoothstep(0.72,0.98)` / `smoothstep(0.005,0.25)` 自动推导；
  - 可选「仍叠加几何保险」（轴向截断 / 法线朝向 / 拓扑连通），防止背面或不相连皮肤被灰度误伤；
  - 留空则仍是原来的「按物理半径生成」流程。

#### 测试补强：Auto 路由回归 + 用户工程实测

- 新增 `BackendRouterTests`（4 个 EditMode 用例）：Unity 内置 + `Auto` → 路径 A；lilToon + `Auto` → 路径 B；
  lilToon + `Auto (Aggressive)` → 路径 A（同源细分）；显式选择永远被尊重。
- EditMode 测试总数 **23**，在用户实际工程内 **23/23 PASS**。
- 用户工程内的真实 Avatar 自检（Milltina + 完整 VRCFury 构建）通过：
  `layers=17 params=80`、`[VF138] Tug/Pull`（Idle/Latched/SnapBounce）、
  `VF_xxx_Tug_SPS_{Depth,PlugRadius,Velocity}` + `…/Smoothed/Pass1,Pass2`、`injectedParamWrites=31`、
  `clipsWithTugBlendShapeCurves=2` —— 证明 Round 5 的注入源修复在真实 Avatar 上有效。

#### 修复：`Cannot inject parameter '__sps_depth_local' … the source does not support this parameter`

- **根因**：`VrcFuryBridge` 之前会沿父链向上找「最近的 VRCFury 组件」当作注入源。真实 Avatar 的根节点上
  往往本来就挂着 VRCFury（例如 `FixWriteDefaults`），于是注入源被错误地解析成了**根节点**，
  而 VRCFury 的 `ParameterInjectService` 只接受 `socket.owner()`（= Socket 组件自己所在的物体），
  校验失败后**直接中断整个 Avatar 构建**（弹窗 `VRCFury Error: Failed to build VRCFury component`）。
- **修复**：注入源固定取 `inst.Socket.Owner`（Socket 组件自身的 GameObject）；并新增 `HasSocketOn` 前置校验——
  若该物体上确实没有 SPS Socket，则**跳过** Inject Parameters 并打明确错误，而不是让 VRCFury 把整包构建打挂。
- **回归用例**：`SpsTugVrcFuryBuildTest` 现在会先在 Avatar 根上放一个 VRCFury `FullController` 复现该场景，
  再断言注入仍成功（`tugParams` 三条 + 写入曲线）。

#### 端到端验证：VRCFury 完整构建自检（CI 可跑）

- 新增 `SpsTugVrcFuryBuildTest`（菜单 `Run VRCFury Full-Build Test` + `RunBatchCli`）：
  自建最小 Avatar（Body + VRCFury SPS Socket + 组件），直接调用
  `VRCBuildPipelineCallbacks.OnPreprocessAvatar` 走 **NDMF + 本工具 + VRCFury** 的真实预处理器链，
  断言合并后的 FX 里存在 `Tug/Pull`、`Tug_SPS_*`、参数写入曲线与形态键曲线。
- CI 实测（干净工程）：`preprocess=True 3.4s`、`fx='VRCFury FX' layers=8 params=53`、
  `tugParams=VF_xxx_Tug_SPS_{Depth,PlugRadius,Velocity}` + `…/Smoothed/Pass1,Pass2`、
  `injectedParamWrites=31`、`blendShapeCurves=5`。
  其中 `…/Smoothed/Pass*` 反过来证明了 **`velocitySmoothing` 经 `smoothedPrms` 真的生效**。

#### 参数平滑与遮罩持久化

- **`velocitySmoothing` 真正生效**：`VrcFuryBridge` 通过反射往 VRCFury 的
  `FullController.smoothedPrms` 追加一条平滑配置（`Neg10kTo10k` 范围、时长取 `velocitySmoothing`），
  VRCFury 会生成平滑副本并把本控制器对该参数的**读取**改写成平滑值 —— 不需要在 Animator 里做 EMA 算术，
  也不增加图层。Smoke Test 新增断言 `smoothedPrms ≥ 1`。
- **遮罩持久化加固**：路径 A 的派生材质之前引用的是**内存里的**线性遮罩贴图，一旦 NDMF 序列化时
  引用链被裁剪/延迟加载，材质就会采样空贴图（表现为「完全不形变」）。现在通过 `BuildContext.AssetSaver`
  显式把线性遮罩存成独立资产再赋值，保证材质与贴图在同一 NDMF 序列化批次里持久化。
  新增 `Tools ▸ SPS Socket Tug ▸ Run Mask Durability Test`（`SpsTugMaskDurabilityTest`），
  校验「派生材质的 `_StretchMaskTex` 是否已持久化为资产 + RGBA32 + 无 Mipmap」，并支持 batchmode。

#### 健壮性：路径 A 的「先备后改」与自动回退

- `PathA_GpuTessellationBackend.Apply` 调整顺序：**先把细分着色器准备好**（含 lilToon 同源着色器的生成与
  同步导入），再去克隆网格 / 切分 Submesh。这样着色器失败时渲染器尚未被改动。
- `SpsTugPipeline` 新增 `TryFallbackToPathB`：路径 A 抛异常时自动降级到路径 B 并重建动画，避免
  「配置了却什么都没发生」的静默失败。
- 新增后端模式 **`Auto (Aggressive)`**（枚举值 4，追加不破坏旧序列化）：lilToon 也优先走同源细分，
  `CanApply` 不通过或构建失败时自动回退路径 B。

#### 路径 C：四向 Contact 倾斜层（默认关闭）

- `SpsTugAnimBinding` 追加 `TiltEnabled / TiltMaxAngle / TiltUpParam / TiltDownParam / TiltLeftParam / TiltRightParam`
  （仅追加，不破坏既有签名）。
- `TugAnimatorGenerator` 新增 `Tug/TiltPitch` 与 `Tug/TiltYaw` 两层：2D Freeform Cartesian 双线性复现
  `(Down−Up)×maxAngle`（俯仰 → `m_LocalEulerAngles.x`）与 `(Right−Left)×maxAngle`（偏航 → `.y`），
  4 个角点即可精确表达线性差，无需在 Animator 里做减法。
- 路径 C 后端在真正生成 4 个 Proximity 接收器后自动填 binding；`enableFourWayContactTilt` 默认仍为 false。
- `Run Path C Bone Test` 增加断言：4 个接收器、两层存在、4 个 `SPS_Tug_Prox*` 参数、树类型与角点角度
  （CI 实测 `contactReceivers=4`、`layers=Tug/Pull,Tug/TiltPitch,Tug/TiltYaw`、`pitchMaxDeg=22.0`）。

#### 路径 A：lilToon 同源细分适配器（实验性，需显式选择）

- **`LilToonTessShaderGenerator`**：构建期把 lilToon 的 `Shader/Includes/**`（含
  `VRC Light Volumes/` 子目录）与 `ltspass_tess_*` / `lts_tess*` 复制到内容寻址缓存
  `Assets/SpsSocketTug_GeneratedCache/LilToonTess/<hash>/`，在 `lil_tessellation.hlsl` 的
  `domain()` 中、调用原 `vert()` 之前插入一句形变，于是**光照/描边/MatCap/阴影全部由 lilToon 原代码执行**，
  与原材质 100% 同源。生成器逻辑版本参与哈希，改代码会自动换新目录；缓存可随时整目录删除。
- **属性模板与形变头文件**：`Shaders/Templates/LilToon/LilToonTessProperties.txt`、
  `Shaders/Templates/LilToon/SpsTugLilToonDeform.hlsl`（转到包内维护，不在 C# 里写长字符串）。
- **核心库新增** `SpsTugEvaluatePointSimpleWS`：给「只有插值后的位置/UV、没有三角形三角点」的注入点
  复用的单点形变求值版本（数学与细分版一致，省掉 Phong 项）。
- **Auto 路由保持保守**：lilToon/Poiyomi 在 `Auto` 下仍走路径 B；lilToon 用户显式把后端设为
  `GPU Shader Tessellation` 才会启用同源细分。
- **新自检** `Tools ▸ SPS Socket Tug ▸ Run lilToon Same-Source Tessellation Test`
  （`SpsTugLilToonAdapterTest`）：真实构建 + 校验生成着色器、缓存结构、编译消息与材质参数；
  支持 `-executeMethod ...RunBatch` 在 batchmode 里跑（已实测 PASS，wrapper 与 pass 着色器均 0 条编译报错）。

- **配置组件** `SpsSocketTugComponent`（`IEditorOnly`）：三要素必填槽（`targetSpsSocket` /
  `targetMesh` / `stretchMask`）＋ 四组高级设置（`geometry` / `dynamics` / `tessellation` / `physBone`）；
  `Reset()` 自动填自身与根节点下的 `Body`。
- **NDMF 插件** `SpsSocketTugPlugin`：
  `Generating`（`.BeforePlugin("nadena.dev.modular-avatar")`）→
  `Transforming`（`.AfterPlugin("nadena.dev.modular-avatar")`）→ `Optimizing`（兜底清理）。
- **Transforming 阶段重新解算几何**：`SpsTugPipeline.RefreshSocketGeometry` 在 MA 合并骨骼/网格之后
  重新解析一次 Socket 原点与轴向，避免坐标过期。
- **校验器** `SpsTugValidator`：缺槽位、找不到 Socket、网格未开 Read/Write、**缺 UV0**、
  无 submesh、渲染器无材质、渲染器与组件不在同一根节点、遮罩 sRGB/压缩、
  `maxPullDistance` 与 `pullStartDepth` 关系异常、**Socket 类型为 Ring/RingOneWay 或 Add Light=None** 的提示。
- **Socket 解析** `SpsTugSocketResolver`：反射解析 VRCFury 的 internal 类型 `VF.Component.VRCFuryHapticSocket`
  （两次扫描：全名 → 短名），读取 `position` / `rotation` 偏移，输出渲染器局部空间原点与外法线，
  并用遮罩区顶点平均法线做**极性自动纠正**。

#### 遮罩

- **解码** `SpsTugMask`：`Graphics.Blit` + `ReadPixels`，**不要求贴图勾 Read/Write**、支持压缩格式；
  按 `isDataSRGB` 还原作者绘制值；单通道自动推导 Pinch/Tess；四通道直读 RGBA。
- **`HasActiveArea` 修正**：R / G / B **任一通道有值**即视为有效（此前只看 B，会把只画了 R/G 的手绘遮罩
  误判为全黑）；新增 `HasPullArea` 与「只画了 B 通道」的专门警告。
- **线性贴图懒加载**：`LinearTexture` 只在路径 A 需要时才生成，路径 B/C 不再白白占显存。

#### 路径 B：构建期细分 + 形态键

- **红绿共形局部细分** `ConformalMeshSubdivider`（**新实现**）：
  - 三角形按 UV0 处 `Tess > 0.01` 分类为红色（活动）三角形；
  - 红色 1 拆 4、被波及 1~2 条边的邻居 1 拆 2 / 1 拆 3 绿色缝合；
  - 边中点以 `(minIndex,maxIndex)` **全局共享**，因此不产生 T 型顶点；
  - 绿色过渡三角形**永不**升级为红色，细分范围严格贴合遮罩；
  - 逐层执行，`levels` 上限 3；
  - 插值 position（遮罩内用 Phong 切平面圆润 0.25 混合）/ normal（归一化平均）/
    tangent（Gram-Schmidt 正交化 + 保留 `w`）/ UV0~UV7 / 顶点色；
  - **既有全部形态键帧**的 `deltaVertices/deltaNormals/deltaTangents` 线性插值扩展，
    `ClearBlendShapes` 后逐帧重建（全零切线增量自动降为 `null` 省 1/3 内存）；
  - 预算保护：顶点上限 200 万、形态键数据上限 900MB，超限提前停止并给中文原因；
  - 健壮性：越界/退化三角形跳过并计数、NaN/Inf 自检、任何失败都**在修改网格前**原样返回；
  - `ValidateWatertight`：索引合法性 + 未使用顶点 + 非流形边 + 边界边自检。
- **骨骼权重插值** `ConformalBoneWeights`：基于 `GetAllBoneWeights` / `GetBonesPerVertex` 的
  NativeArray 路径，同骨骼求和、取前 4、归一化到 1。
- **形态键烘焙** `ProceduralBlendShapeBaker`：一个 4 帧拉伸形态键（25/50/75/100）＋ 一个 1 帧内陷形态键；
  `deltaNormals` 用变形后面积加权面法线重算并做符号保护。
- **`PathB_SubdivBlendShapeBackend`**：克隆网格 → 细分（`levels = 0` 时跳过）→ 烘焙 → 填 `Binding`；
  **形态键数 > 60 的网格自动跳过细分**并给中文警告（位移仍正确，只是轮廓精度受限）。
- `tessellation.buildTimeSubdivLevels` 默认值改为 **0**（默认不细分），Inspector Tooltip 说明代价与 60 帧阈值。

#### 路径 C：程序化骨骼 + PhysBone

- `PathC_ProceduralBoneBackend`（**新实现**，`PathCImplemented = true`，仅显式选择时生效）：
  克隆网格 → `ProceduralBoneRigBuilder.Build` → 填 `Kind = BoneTransform` 的 `Binding`。
- `ProceduralBoneRigBuilder`：
  - 主导父骨骼投票（遮罩内顶点累计权重最高者）；
  - `__SpsTug_Anchor_` → `__SpsTug_Driver_` → `__SpsTug_DeformPB_` → `__SpsTug_DeformPB_End` 四级链；
  - `renderer.bones` / `bindposes` 扩充 + 按遮罩非线性剥离原蒙皮权重到新骨骼；
  - `VRCPhysBone`：`Advanced` 积分、`Immobile=World`、`LimitType.Angle`，
    `allowGrabbing/allowPosing/allowCollision = AdvancedBool.False` 且
    `grabFilter/poseFilter/collisionFilter` 全部 `allowSelf = allowOthers = false`；
  - 可选四向 `VRCContactReceiver`（`Proximity`、`localOnly = true`）与
    `SPS_Tug_Prox{Up,Down,Left,Right}_{id}` 参数。
- 构建日志完整报告父骨骼、Anchor 名、新骨骼索引、剥离顶点数、PhysBone 参数、Contact 数量。

#### 路径 A：GPU 硬件曲面细分

- `PathA_GpuTessellationBackend`（**新实现**）：
  - `CommonMesh/SubmeshIsolationProcessor` 做**原地子网格切分**：遮罩核心区 + 一圈零遮罩缓冲环
    移到新追加的 submesh，其余三角形原样留在原 submesh；只改索引缓冲，
    顶点/骨骼权重/形态键零改动（探针、Anchor、bounds、既有动画天然继承）；
    报告边界泄漏顶点数（R/G 扩散到 B 之外会提示接缝折痕）；
  - `new Material(original)` 100% 属性拷贝 → 换成 `Hidden/SpsSocketTug/Standalone Tessellated`
    → `SpsTugShaderFamilyDetector.CopyVisualProperties` 跨家族迁移属性 → 写入
    `_StretchMaskTex` / `_SocketLocalOrigin` / `_SocketLocalAxis` / 全部几何参数 /
    `_MaskChannelMode = 1`；
  - 材质槽按需补齐（避免 Missing Material），`ctx.AssetSaver` 尽力持久化网格/材质/遮罩贴图；
  - 填 `Kind = MaterialProperties` 的 `Binding`。
- `SpsTugShaderFamilyDetector`：家族枚举（`Missing` / `UnityBuiltinOpaque` / `UnityBuiltinAlpha` /
  `UnityBuiltinUnlit` / `LilToon` / `Poiyomi` / `ThirdParty`）+ `WarnOnce` + 近似还原策略。
- `Shaders/Templates/Standalone_SpsTug_Tess.shader`（`Hidden/SpsSocketTug/Standalone Tessellated`）：
  Hull/Domain 硬件细分，`ForwardBase` / `ForwardAdd` / `ShadowCaster` 三 Pass 全部带
  `#pragma hull` + `#pragma domain`，`#pragma target 5.0`（需要 DX11）。
- **Auto 路由收紧**：`PathAImplemented = true`，但 `CanApply` 只对
  **Unity 内置不透明 / Unlit** 材质返回 true；lilToon / Poiyomi / 第三方 / 透明材质
  在 Auto 下**拒绝并回退路径 B**（强选时才放行，并给「无法像素级复刻」警告）。

#### UI 与工具

- **自定义 Inspector** `SpsSocketTugEditor`：四色诊断横幅（缺 Body / 缺 Socket / 缺遮罩 /
  贴图导入异常 / 网格不可读）、一键修复按钮（`自动定位 Body`、`选择已有 Socket ▾`、
  `一键烘焙初始遮罩...`、`优化源贴图导入设置`、`修复网格 Read/Write`、
  `Auto-fill from this object`）、多选编辑、高级折叠面板、`✔ 已就绪 | 预计后端：…` 状态行。
- **编辑期 Scene 预览** `SpsTugScenePreview`：`Preview Stretch` 滑条 + `Show Mask Heatmap`
  （红=Pull / 绿=Pinch / 蓝=Tess）+ 变形线框叠加，**不修改网格**，Play Mode 下不生成预览。
- **遮罩烘焙器** `QuickRingMaskBakerWindow` + `SpsTugMaskBakerUtil`：
  Socket 局部柱面距离算权重 → **沿网格拓扑边 BFS 泛洪**（不误涂不连通部位）→
  4~8 像素边缘膨胀 → 512/1024 RGBA PNG → 自动关 sRGB / 关压缩 / 关 Mipmap 并填入组件。
- **菜单** `SpsSocketTugMenu`：`GameObject ▸ SPS Socket Tug ▸ Add to Selection (添加组件)`、
  `Tools ▸ … ▸ Mask Baker (遮罩烘焙器)...`、`Auto-fill Selected Components (自动填充三要素)`、
  `QuickStart 使用指南`。
- **脚手架** `SpsTugQuickSetup`：`GameObject ▸ SPS Socket Tug ▸ Setup on Selected Body`
  （自动建 Socket + 挂组件，全部走 `Undo`）、`Tools ▸ … ▸ Find Avatars Missing Mask`。
- **样例** `Samples~/QuickStart/`：`SpsSocketTug_QuickStart.prefab` + `README.md`；
  `package.json` 的 `samples` 已指向该真实目录。

#### 测试

- `Editor/Tests/`：`SpsTugSmokeTest`、`SpsTugRealAvatarTest`、`SpsTugPathCTest`、`SpsTugSubdivTest`、
  `SpsTugPathATest`（五个菜单入口）。
- `Editor/Tests/EditMode/`：`DeformationMathTests`(8)、`MaskTests`(4)、
  `TugAnimatorGeneratorTests`(5)、`PipelineTests`(1)，共 **18 个 EditMode 测试**。

### Verified

- `tools/compile-check.ps1`（复用 Unity 生成的 `.rsp`，不启动编辑器，不再受 32767 字符命令行限制）→
  `runtime ok (1 files)` / `COMPILE OK (… editor files, 0 warnings)`（最终实测 38 个编辑器文件；
  该数字随开发推进增长）。
- **Unity Test Runner → EditMode**：`Vrc.SpsSocketTug.Editor.Tests` 18 个测试全绿。
- 菜单自检：`Run Integration Smoke Test`、`Run Path C Bone Test`、`Run Conformal Subdivision Test` 通过。
- **真实 Avatar 走完整 VRCFury 构建已验证**：合并后的 FX 层里出现 `[VFxxx] Tug/Pull` 层、
  `VF_xxxxxx_Tug_SPS_Depth / PlugRadius / Velocity` 三个参数以及写入这些参数的动画曲线。
- 细分自检覆盖：索引合法、无 T 型顶点、既有形态键帧数与内容完整。
- 非破坏性：源网格经 `Object.Instantiate` 克隆后才被修改（SmokeTest 断言 `mesh != originalMesh`）；
  路径 B/C 不读也不写 `sharedMaterials`。
- VRCFury 参数名核对：`__sps_depth_local` / `__sps_plug_radius_local` / `__sps_velocity_local`
  与 `FuryFullController.AddInjectedParam(GameObject, string, string)` 在 `com.vrcfury.vrcfury`
  （1.1526.0）中实际存在。
- SDK 3.10.6 PhysBone API 核对：`allowGrabbing/allowPosing/allowCollision` 为
  `VRCPhysBoneBase.AdvancedBool`，权限过滤在 `grabFilter/poseFilter/collisionFilter`；
  `VRCContactReceiver` 用 `localOnly`。

### Experimental

- **路径 A 的视觉一致性是「近似」而非「像素级」**：独立细分着色器只对 Unity 内置不透明/Unlit
  做近似还原；lilToon / Poiyomi / 第三方在 Auto 下被拒绝，强选时会收到警告。
  未实现任何 lilToon / Poiyomi 着色器适配器（`LilToonTessShaderName` 与
  `PoiyomiPatchedPrefix` 仍是未被引用的常量）。
- **路径 A 需要 DX11**（`#pragma target 5.0` + Hull/Domain）；在不支持曲面细分的平台上该材质无法正确渲染，
  没有运行时降级方案（兜底是改回 Auto/路径 B）。
- **路径 A 的 `Tug/Dynamic` 层**（半径 × 速度 2D 混合树）只在路径 A 生成；路径 B/C 下这两个参数是死值。
- **四向 Contact 倾斜只完成一半**：生成 4 个 `localOnly` Receiver 与 `SPS_Tug_Prox*` 参数，
  但**没有「接近度 → 骨骼旋转」的动画层**，因此 `enableFourWayContactTilt` 默认 `false`，
  打开也不会有倾斜效果。
- **`velocitySmoothing` 无消费者**：没有 EMA 速度差分层，`Tug_SPS_Velocity` 只是透传给路径 A 材质。
- **模式 D1（`DirectGridScan3D`）未实现**：`SpsSocketTugGridScanD1.hlsl` 不存在，
  `targetTrackingMode` 无消费者。
- **伴生渲染器（`CompanionChildRenderer`）未实现**：`meshIsolationMode` 无消费者，路径 A 固定用原地切分。
- **`syncOutlinePass` / `syncShadowCasterPass` 无消费者**：独立着色器自带精简 Pass，但没有逐 Pass 注入框架。
- **`entryRadius` 仅用于 `ReferenceRadiusLocal` 与预览**，无构造成果。

### Planned

- lilToon / Poiyomi 专用细分适配器（`LilToonTessShaderAdapter` / `PoiyomiTessShaderPatcher`
  + 内容寻址 `.shader` 缓存）——路径 A 达到「像素级一致」的前提。
- 模式 D1：扫描 VRCFury `_VFGridFinal` 的三维斜向牵引 + 40° 安全圆锥钳制。
- 四向 Contact 的「接近度 → Driver 旋转」动画层（补齐 `enableFourWayContactTilt`）。
- 伴生渲染器隔离策略与其 9 项渲染对齐协议。
- EMA 速度差分层（让 `velocitySmoothing` / 路径 B·C 的速度手感真正生效）。
- 把生成的网格/材质/控制器统一纳入 `ctx.AssetContainer`（当前路径 A 已尽力 `AssetSaver`，B/C 仍是内存对象）。

### Known issues

- `package.json` **没有**声明 `com.vrcfury.vrcfury`（它不是 VPM 注册表包），
  而 `Vrc.SpsSocketTug.Editor.asmdef` 硬引用 `VRCFury` + `com.vrcfury.api`：缺包时表现为 `CS0246`。
  安装前请先装 VRCFury。
- 路径 B 的遮罩是 **UV 空间**的：映射到同一 UV 区域的其他部位会一起拉伸。
- 路径 B 烘焙时幅度按 `referencePlugRadius` 算死，**不随实际 Plug 粗细变化**（该能力只在路径 A）。
- 路径 B 的法线增量统计**所有 submesh** 的三角形（`Bake(..., triangleFilter: null)`）。
- `ValidateWatertight` 对**开放曲面**（带眼/嘴开孔的身体）会返回 false（会单独报告边界边数量），
  这属于正常情况，不代表细分出错。
- 细分在形态键 > 60 的网格上被自动跳过：这是有意的保护，但意味着这类 Avatar 只能拿到原始精度。
