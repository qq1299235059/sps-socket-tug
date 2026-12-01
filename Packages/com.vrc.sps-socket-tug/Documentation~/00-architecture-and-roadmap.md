# 00. 架构与路线图

> **状态：路径 B、路径 C、UI 均已实现；路径 A 已实现但对材质家族有条件（Auto 下仅 Unity 内置）；
> lilToon/Poiyomi 适配器、模式 D1、四向 Contact 倾斜层未完成。**
> 本文描述仓库现有代码，不是理想设计。

---

## 1. 一句话目标

让 VRCFury SPS Socket 在 Plug 拔出时，把洞口周围的皮肤「粘」出来一段平滑漏斗，超过阈值后崩开回弹；
全程 NDMF 非破坏性构建，原始 FBX / 材质 / FX 控制器零改动，构建后不残留任何运行时脚本。

---

## 2. 真实目录与完成度

```text
Packages/com.vrc.sps-socket-tug/
├── package.json                                  # v0.9.0；unity 2022.3；samples → Samples~/QuickStart
├── README.md / CHANGELOG.md / LICENSE.md
├── Documentation~/                               # 本手册
├── Runtime/
│   ├── Vrc.SpsSocketTug.Runtime.asmdef           # 只引用 VRC.SDKBase
│   └── Components/SpsSocketTugComponent.cs       # ✅ IEditorOnly 配置组件
├── Editor/
│   ├── Vrc.SpsSocketTug.Editor.asmdef
│   ├── AssemblyInfo.cs                           # ✅ InternalsVisibleTo（供 EditMode 测试）
│   ├── Core/
│   │   ├── SpsTugInstance.cs                     # ✅ 实例 / 绑定 / 常量
│   │   ├── SpsTugBuildState.cs                   # ✅ 跨阶段状态
│   │   ├── SpsTugMask.cs                         # ✅ 解码 + HasActiveArea/HasPullArea + 懒加载线性贴图
│   │   ├── SpsTugSocketResolver.cs               # ✅ 反射解析 + 自动极性
│   │   ├── SpsTugMeshUtil.cs                     # ✅ 可读性 / 克隆 / 活动 submesh
│   │   └── SpsTugDeformationMath.cs              # ✅ 与 HLSL 同构
│   ├── Backends/
│   │   ├── ISpsTugBackend.cs                     # ✅ 接口 + Auto 路由
│   │   ├── PathA/PathA_GpuTessellationBackend.cs # ✅ 切分 + 派生材质 + 参数写入
│   │   ├── PathA/SpsTugShaderFamilyDetector.cs   # ✅ 家族识别 / 近似还原 / WarnOnce
│   │   ├── PathB/ConformalMeshSubdivider.cs      # ✅ 红绿共形细分 + 预算 + 水密自检
│   │   ├── PathB/ConformalBoneWeights.cs         # ✅ NativeArray 骨骼权重插值
│   │   ├── PathB/ProceduralBlendShapeBaker.cs    # ✅ 4+1 帧形态键 + 法线增量
│   │   ├── PathB/PathB_SubdivBlendShapeBackend.cs# ✅
│   │   ├── PathC/PathC_ProceduralBoneBackend.cs  # ✅
│   │   └── PathC/ProceduralBoneRigBuilder.cs     # ✅ 四级链 / 权重剥离 / PhysBone / Contact
│   ├── CommonMesh/SubmeshIsolationProcessor.cs   # ✅ 原地 Submesh 切分（核心区 + 缓冲环）
│   ├── VrcFuryInterop/
│   │   ├── VrcFuryBridge.cs                      # ✅ FullController + 3 条注入
│   │   └── TugAnimatorGenerator.cs               # ✅ 三态锁存 + 三种绑定 + Tug/Dynamic
│   ├── Plugin/
│   │   ├── SpsSocketTugPlugin.cs                 # ✅ 3 个阶段
│   │   ├── SpsTugPipeline.cs                     # ✅ 编排 + Transforming 重解算 + 销毁组件
│   │   └── SpsTugValidator.cs                    # ✅ 中文校验
│   ├── UI/
│   │   ├── SpsSocketTugEditor.cs                 # ✅ 自定义 Inspector
│   │   ├── SpsTugScenePreview.cs                 # ✅ 编辑期线框/热力图预览
│   │   ├── QuickRingMaskBakerWindow.cs           # ✅ 遮罩烘焙窗口
│   │   ├── SpsTugMaskBakerUtil.cs                # ✅ 柱面距离 + BFS 泛洪 + 膨胀 + PNG
│   │   ├── SpsSocketTugMenu.cs                   # ✅ 菜单
│   │   └── SpsTugUiUtil.cs                       # ✅ AutoWire / 横幅 / 一键修复
│   ├── Tools/SpsTugQuickSetup.cs                 # ✅ GameObject 菜单脚手架 + 缺遮罩扫描
│   └── Tests/
│       ├── SpsTugSmokeTest.cs                    # ✅ 内存最小 Avatar 端到端
│       ├── SpsTugRealAvatarTest.cs               # ✅ 真实 Avatar 克隆 + VRCFury 构建
│       ├── SpsTugPathCTest.cs                    # ✅ 路径 C 骨骼自检
│       ├── SpsTugSubdivTest.cs                   # ✅ 共形细分自检
│       └── EditMode/                             # ✅ 18 个测试（数学/遮罩/动画/管线）
├── Shaders/
│   ├── Includes/SpsSocketTugCore.hlsl            # ✅ 共享数学库
│   └── Templates/Standalone_SpsTug_Tess.shader   # ✅ Hidden/SpsSocketTug/Standalone Tessellated
└── Samples~/QuickStart/                          # ✅ 预制件 + README
```

**仍然不存在**：lilToon / Poiyomi 细分适配器、`Shaders/Includes/SpsSocketTugGridScanD1.hlsl`、
伴生渲染器（`CompanionChildRenderer`）实现、`.lilcontainer` 模板。

---

## 3. 类职责

### 3.1 数据层

| 类型 | 职责 |
| :--- | :--- |
| `SpsSocketTugComponent` | 用户唯一要挂的东西：三要素 + 四组设置；`IEditorOnly`，构建期销毁 |
| `SpsTugGeometrySettings` | 锁存阈值 / 起始深度 / 最大拉出 / 衰减幂 / 唇缘收束 / 参考半径 / 轴向覆盖 |
| `SpsTugDynamicsSettings` | 速度摩擦（仅路径 A）、回弹时长、过冲比例 |
| `SpsTugTessellationSettings` | `buildTimeSubdivLevels`（默认 0）/ 路径 A 细分倍率与 Phong / submesh 选择 |
| `SpsTugPhysBoneSettings` | 路径 C 的 PhysBone 参数 + 四向 Contact 开关（默认 false） |

### 3.2 构建期上下文

| 类型 | 职责 |
| :--- | :--- |
| `SpsTugInstance` | 一次「组件 → 后端」的完整上下文：Socket / 渲染器 / 网格 / 遮罩 / 后端 / 控制器 / 桥 / `Binding` |
| `SpsTugSocketInfo` | Socket 原点与外法线（**渲染器局部空间**）、世界缩放、参考半径 |
| `SpsTugAnimBinding` | 后端唯一产出物：目标种类 + 渲染器/骨骼 + 阈值与回弹参数 |
| `SpsTugBuildState` | 挂在 `BuildContext` 上，跨阶段传实例列表与幂等标志 |
| `AnimatorControllerHolder` | 包一层 `AnimatorController`，避免 Core 层直接暴露编辑器类型 |

### 3.3 后端

```csharp
internal interface ISpsTugBackend
{
    SpsTugBackendMode Mode { get; }
    string DisplayName { get; }
    bool CanApply(SpsTugInstance inst, out string reason);
    void Apply(SpsTugInstance inst, BuildContext ctx);   // 必须填写 inst.Binding
}
```

后端只负责形变载体，动画曲线统一由 `TugAnimatorGenerator` 按 `Binding` 生成——
这是三条路能共享同一套三态状态机的原因。

---

## 4. 数据流

1. **Generating**：`GetComponentsInChildren<SpsSocketTugComponent>` → `Validate` → `TryResolve` →
   `SpsTugMask.Load` → 自动极性 → 选 submesh → `SpsTugBackendRouter.Resolve` →
   `CreateController` → `VrcFuryBridge.CreateBridge`。
2. **Transforming**：`RefreshSocketGeometry`（MA 之后重新解算）→ `CanApply` → `Apply` →
   `TugAnimatorGenerator.Build` → 销毁组件 → 清空列表。
3. **Optimizing**：扫残留组件兜底销毁。
4. **VRCFury 编译**：把 `__sps_*_local` 写进 `Tug_SPS_*`，再合并进 Avatar FX 层。

---

## 5. Auto 路由（代码现状）

```csharp
var requested = inst.Component.backendMode;
if (requested != SpsTugBackendMode.Auto) return requested;   // 显式选择一律尊重

var pathA = Create(SpsTugBackendMode.GpuShaderTessellation);
if (pathA != null && pathA.CanApply(inst, out _))
    return SpsTugBackendMode.GpuShaderTessellation;

return SpsTugBackendMode.BuildTimeSubdivBlendShape;          // 唯一兜底
```

而 `PathA.CanApply` 内部（简化）：

```text
PathAImplemented == true               （默认 true，可被熔断）
&& 网格可读 && 有材质 && 遮罩已解码
&& 能找到 Shader「Hidden/SpsSocketTug/Standalone Tessellated」
&& SubmeshIsolationProcessor.HasActiveCoverage(...)
&& 材质家族 ∈ { UnityBuiltinOpaque, UnityBuiltinUnlit }      ← 关键
```

因此：

- **lilToon / Poiyomi / 第三方 / 透明材质**：Auto → 路径 B（`CanApply` 返回 false 并给中文原因）；
- **Unity 内置不透明/Unlit**：Auto → 路径 A；
- **路径 C 永远不会被 Auto 选中**，必须显式选；
- 显式强选 A/C 时，`CanApply` 的「材质家族 / PathAImplemented / PathCImplemented」检查仍会执行，
  失败则记录错误并跳过该组件（不产生形变）。

---

## 6. 里程碑与实际进度

| 里程碑 | 内容 | 状态 |
| :--- | :--- | :--- |
| M1 | NDMF 骨架 + VRCFury 参数注入 + 三态状态机 | ✅ |
| M2 | 路径 B：构建期共形细分 + 形态键烘焙 | ✅（细分默认关闭，>60 形态键自动跳过） |
| M3 | 原地 Submesh 切分 + 独立细分着色器（路径 A 基础） | ✅ |
| M3.5 | lilToon / Poiyomi 像素级细分适配器 | ⛔ 未开始（这是路径 A 对主流材质可用的前提） |
| M4 | 路径 C：程序化骨骼 + PhysBone | ✅（四向 Contact 倾斜层未完成） |
| M5 | 自定义 Inspector + 一键遮罩烘焙 + Samples | ✅ |

---

## 7. 工程不变式与现状

| 铁律 | 现状 |
| :--- | :--- |
| **非破坏性**：不改用户 FBX / 材质 / AnimatorController 资产 | ✅ 所有网格经 `Object.Instantiate` 克隆；路径 A 的材质也是 `new Material(original)`；SmokeTest 断言 `mesh != originalMesh` |
| **零运行时残留** | ✅ `Runtime/` 只有 `IEditorOnly` 配置组件，构建期 `DestroyImmediate` |
| **严格时序** | ✅ `BeforePlugin` / `AfterPlugin("nadena.dev.modular-avatar")`，并在 Transforming 重解算几何 |
| **渲染零色差** | 路径 B/C ✅（不碰材质）；路径 A ⚠️ 仅对 Unity 内置近似，lilToon/Poiyomi 会被拒绝 |
| **边界零裂缝** | ✅ 路径 B 红绿共形（共享边中点）+ 遮罩外顶点精确零位移；路径 A 靠「核心区 + 一圈零遮罩缓冲环」切分 |
| **防「未插先吸」** | ✅ `Idle → Latched` 要求 `Depth < latchEnterDepth` |
| **VR 单通道立体 / 多 Pass 同步** | 路径 A 的独立着色器带 `UNITY_*_STEREO` 宏链路与 `ForwardBase/ForwardAdd/ShadowCaster` 三 Pass；⚠️ 与 lilToon/Poiyomi 的多 Pass 同步未实现 |
| **单次构建幂等** | ✅ `GeneratingDone` / `TransformingDone` |

---

## 8. 已知架构缺口

1. `SpsTugBuildState.AssetContainerPath` / `RendererSocketCount` / `NextIndex()`、
   `SpsTugInstance.RendererPathForCurves` 仍是未使用代码。
2. 路径 B/C 生成的 `Mesh` / `AnimatorController` 是内存对象；路径 A 会尽量
   `ctx.AssetSaver.SaveAsset`（网格 / 材质 / 遮罩线性贴图）。
3. `package.json` 没有声明 VRCFury（它不是 VPM 注册表包），但 asmdef 硬引用它。
4. 同一 `Body` 上挂多个组件时是链式的（后者从前者改过的 `sharedMesh` 克隆），
   有自动化覆盖但**没有专门的回归测试**。
5. `velocitySmoothing` 没有 EMA 速度差分层；`Tug_SPS_Velocity` 只是透传给路径 A 材质。
