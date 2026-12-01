# 02. NDMF 与 VRCFury 构建管线

> **状态：已实现。** 本文描述的三阶段注册、参数注入、三态锁存状态机、动画曲线生成，
> 都是 `Editor/Plugin/`、`Editor/VrcFuryInterop/` 中的实际代码。
> 可以用 `Tools/SPS Socket Tug/Run Integration Smoke Test` 与
> `Tools/SPS Socket Tug/Run Real-Avatar Integration Test (VRCFury build)` 复现其中的断言。

---

## 1. 阶段注册

```csharp
[assembly: ExportsPlugin(typeof(SpsSocketTugPlugin))]

protected override void Configure()
{
    InPhase(BuildPhase.Generating)
        .BeforePlugin("nadena.dev.modular-avatar")
        .Run("SPS Socket Tug: 校验并生成 VRCFury 参数桥接", SpsTugPipeline.Generating);

    InPhase(BuildPhase.Transforming)
        .AfterPlugin("nadena.dev.modular-avatar")
        .Run("SPS Socket Tug: 应用网格与变形资产", SpsTugPipeline.Transforming);

    InPhase(BuildPhase.Optimizing)
        .Run("SPS Socket Tug: 清理配置组件", SpsTugPipeline.Cleanup);
}
```

### 为什么把参数注入放在 MA 之前、几何改动放在 MA 之后

```mermaid
sequenceDiagram
    participant SDK as VRChat SDK（Play Mode 预览或上传）
    participant G as 本插件 · Generating（Before MA）
    participant MA as Modular Avatar
    participant T as 本插件 · Transforming（After MA）
    participant VF as VRCFury 编译器
    participant O as 本插件 · Optimizing / AAO

    SDK->>G: 开始处理
    Note over G: 校验配置 → 解析 Socket → 解码遮罩<br/>建 FX 控制器 → 建 FullController + 3 条注入
    G->>MA: 交出场景
    Note over MA: 合并网格 / 合并骨骼 / 转换组件
    MA->>T: 网格与骨骼已定型
    Note over T: 克隆网格 → 烘焙形态键 → 写动画曲线<br/>销毁 SpsSocketTugComponent
    T->>VF: 交出 FullController
    Note over VF: 编译注入：<br/>__sps_depth_local → Tug_SPS_Depth<br/>__sps_plug_radius_local → Tug_SPS_PlugRadius<br/>__sps_velocity_local → Tug_SPS_Velocity<br/>再合并进 Avatar 的 FX 层
    VF->>O: 进入收尾
    Note over O: 兜底清理残留组件<br/>AAO 等优化器扫描到形态键/参数已被动画引用，不会误删
```

- **Generating 在前**：Socket 即使位于尚未展开的 MA 预制件里，物体引用依然可查；
  同时 VRCFury 的路径追踪机制会跟着 MA 的骨骼/网格移动自动修正。
- **Transforming 在后**：MA 已经合并完网格、骨骼与形态键，此时对「最终成型」的 `Body` 做克隆与烘焙，
  骨骼索引、材质数组都处于稳定态，不会与 MA 冲突。

---

## 2. Generating 阶段做了什么

入口 `SpsTugPipeline.Generating(BuildContext ctx)`：

```text
state = ctx.GetState<SpsTugBuildState>()      // 幂等：GeneratingDone 已置位就返回
components = root.GetComponentsInChildren<SpsSocketTugComponent>(true)
for comp in components:
    diag = SpsTugValidator.Validate(comp)
    打印 Warnings；有 Errors 则 LogError + continue
    BuildInstance(ctx, state, comp)           // 单个实例的全部初始化，异常被捕获并打印
```

`BuildInstance` 的顺序（每一步都不可换位）：

1. `Id = state.Instances.Count + 1`，格式化成两位（`01`、`02`…）；
2. `SpsTugSocketResolver.TryResolve` → 失败打印中文原因并**放弃该实例**（不会建控制器，也不会建桥）；
3. 若 `geometry.overrideSocketAxis`：叠加 `localOriginOffset`，把 `localOutwardAxis` 归一化后覆盖轴向
   （零向量时回退 `Vector3.forward`）；
4. `SpsTugMask.Load(stretchMask, maskChannelMode)`；
5. 若 `autoDetectAxisPolarity && !overrideSocketAxis`：`ApplyAutoPolarity`；
6. 若 `invertOutwardAxis`：轴向取反；
7. 选 submesh：`autoDetectSubmeshIndex ? FindActiveSubmesh(...) : Clamp(manualSubmeshIndex, ...)`；
8. 遮罩两级告警：`HasActiveArea == false`（R/G/B 全 0）→「遮罩全黑，将不会产生任何变形」；
   否则若 `HasPullArea == false`（只有 B 通道）→「只绘制了 B（细分缓冲）通道…实际不会产生任何形变」；
9. `SpsTugBackendRouter.Resolve` 定后端；
10. `TugAnimatorGenerator.CreateController($"SPS_Tug_{avatarName}_{id}")`；
11. `VrcFuryBridge.CreateBridge(instance, comp.transform)`；
12. 加入 `state.Instances`，打印一行接入日志。

**注意**：`BuildInstance` 里没有 try/catch，异常由外层的 `Generating` 循环捕获
（日志形如「初始化失败（物体路径）：…」）。

---

## 3. Socket 解析（`SpsTugSocketResolver`）

VRCFury 的 `VF.Component.VRCFuryHapticSocket` 是 **internal** 类型，因此不能直接引用，只能反射：

1. 遍历 `AppDomain.CurrentDomain.GetAssemblies()`，先按全名 `VF.Component.VRCFuryHapticSocket` 匹配；
2. 找不到则再遍历一次按短名 `VRCFuryHapticSocket` 匹配（兼容 VRCFury 改命名空间的版本）；
3. 结果缓存（`_cachedSocketType` / `_searched`），一次会话只扫一遍。

几何提取：

```csharp
var offsetPos   = ReadVector3(socket, "position", Vector3.zero);   // 反射字段或属性
var offsetEuler = ReadVector3(socket, "rotation", Vector3.zero);
var worldPos    = tr.position + tr.rotation * offsetPos;
var worldRot    = tr.rotation * Quaternion.Euler(offsetEuler);
var worldAxis   = (worldRot * Vector3.forward).normalized;          // Socket 的 +Z 视为向外
```

再转到**渲染器局部空间**：

```csharp
OriginLocal      = renderer.transform.InverseTransformPoint(worldPos);
OutwardAxisLocal = renderer.transform.InverseTransformDirection(worldAxis).normalized;
WorldScale       = |renderer.transform.lossyScale.x|;
ReferenceRadiusLocal = max(0.002f, geometry.entryRadius);
```

> **轴向约定**：代码把 Socket 的 `+Z` 当作「向外拔出」方向，并额外提供 `autoDetectAxisPolarity`
> 用遮罩区（Pull > 0.5）顶点的**平均表面法线**做一次符号纠正——两者点积为负就翻转轴向。
> 如果你的 Socket 朝向与身体法线相反，这一步会兜住；想手动控制就关掉它并勾 `invertOutwardAxis`。

`ApplyAutoPolarity` 的采样有步长优化（`step = max(1, vertexCount / 200000)`），10 万顶点也不慢。

---

## 4. VRCFury 参数注入（`VrcFuryBridge`）

```csharp
var bridgeGo = new GameObject("__SpsTug_VF Bridge_" + inst.Id);
bridgeGo.transform.SetParent(parent, false);                       // parent = 组件所在物体

var fullController = FuryComponents.CreateFullController(bridgeGo);
fullController.AddController(inst.Controller.Controller, VRCAvatarDescriptor.AnimLayerType.FX);

// 注意：不要把 Tug_SPS_* 标记为 global param
fullController.AddInjectedParam(sourceObject, "__sps_depth_local",        "Tug_SPS_Depth");
fullController.AddInjectedParam(sourceObject, "__sps_plug_radius_local",  "Tug_SPS_PlugRadius");
fullController.AddInjectedParam(sourceObject, "__sps_velocity_local",     "Tug_SPS_Velocity");
```

`sourceObject` 由 `ResolveVrcFuryOwner(socket.Owner)` 沿父链寻找挂有 `VRCFury` 或 `VF.Model.VRCFury`
组件的物体——VRCFury 的测量注入只接受 Socket 的 `owner()`，找不到就退回 Socket 物体本身。

| 源参数（VRCFury 内部） | 目标参数（我们的控制器） | 控制器默认值 | 用途 |
| :--- | :--- | :--- | :--- |
| `__sps_depth_local` | `Tug_SPS_Depth` | `1.0` | 状态机条件 + `Latched` 混合树位置 |
| `__sps_plug_radius_local` | `Tug_SPS_PlugRadius` | `0.02` | 仅路径 A 使用（材质属性） |
| `__sps_velocity_local` | `Tug_SPS_Velocity` | `0.0` | 仅路径 A 使用（材质属性） |

**为什么不声明成 global**：VRCFury 会按 `FullController` 所在物体给每个实例做唯一化重命名
（构建后能在合并的 FX 里看到 `Tug_SPS_*` 带上 VRCFury 的前缀）。同一个 Avatar 挂多个 Socket Tug 时，
参数不会互相覆盖。这是这套桥接能支持多实例的关键。

`Tug_SPS_Depth` 默认 `1.0` 意味着「完全在外」——构建完的第一帧不会误触发拉伸。
如果 Socket 真的从远处开始，也不会出现「未插先吸」。

### 验证方式

- 自检工具会断言桥接物体上存在 `VF.Model.VRCFury` 组件、其 `content.controllers.Count == 1`、
  `content.injectParams.Count == 3`；
- 真实 Avatar 测试会断言合并后的 FX 层里存在 `Tug_SPS_*` 参数，且能找到写入这些参数的曲线。
  VRCFury 的注入在解析失败时会**直接抛异常**，所以「构建成功 + 参数存在」本身就是链路通的证明。

---

## 5. 三态迟滞锁存状态机（`TugAnimatorGenerator.BuildPullLayer`）

层名 `Tug/Pull`，`blendingMode = Override`，`defaultWeight = 1`，`defaultState = Idle`，
三个状态都 `writeDefaultValues = true`。

### 5.1 转换表

| 从 | 到 | 条件 | 过渡时长 | exitTime |
| :--- | :--- | :--- | :--- | :--- |
| `Idle` | `Latched` | `Tug_SPS_Depth` **<** `latchEnterDepth` | 0.04s | 无 |
| `Latched` | `SnapBounce` | `Tug_SPS_Depth` **>** `maxPullDistance` | 0.02s（骨骼绑定为 0） | 无 |
| `SnapBounce` | `Idle` | 片段播完 | 0s | 1.0 |
| `SnapBounce` | `Latched` | `Tug_SPS_Depth` **<** `latchEnterDepth` | 0.05s | 无 |
| `Latched` | `Idle` | `Tug_SPS_Depth` **>** `maxPullDistance × 4` | 0.08s | 无 |

后两条是兜底：一个是「拔出后立刻又插回去」，一个是「Socket 被瞬移到很远，防止永远卡在 Latched」。

```text
                    Depth < latchEnterDepth (-0.03)
        ┌────────┐ ───────────────────────────────► ┌──────────┐
        │  Idle  │                                  │ Latched  │
        │ latch=0│ ◄─────────────────────────────── │ latch=1  │
        └────────┘   Depth > maxPull × 4（兜底）      └──────────┘
            ▲                                            │  ▲
            │                                    Depth > maxPullDistance
            │                                            ▼  │ Depth < latchEnterDepth
            │  播完（exitTime=1, duration=0）      ┌────────────┐
            └────────────────────────────────────── │ SnapBounce │
                                                    └────────────┘
```

### 5.2 为什么这能防「未插先吸」

条件只有一边：进入 `Latched` 要求 `Depth` **严格小于**一个负阈值。
Plug 只是贴近洞口（`Depth ≈ 0`）时深度不够负，状态机永远停在 `Idle`；`Idle` 把形态键锁 0，
所以「外面有东西靠近」不会让皮肤自己鼓出来。必须真的插进去过，锁存才建立。

### 5.3 三个状态的动画内容（路径 B）

| 状态 | Motion | 曲线 |
| :--- | :--- | :--- |
| `Idle` | `Tug_Idle`（1/60s） | `SPS_Tug_Auto_Pull = 0`、`SPS_Tug_Auto_PushIn = 0` |
| `Latched` | `Tug_LatchedTree`（`Simple1D`，参数 `Tug_SPS_Depth`） | 子片段 0：全部 0；子片段 1：`Pull = 100`。阈值分别 `pullStartDepth` 与 `maxPullDistance` |
| `SnapBounce` | `Tug_SnapBounce`（长度 = `snapBackDuration`） | `Pull`：`0s=100 → 45%=0 → 100%=0`；`PushIn`：`0s=0 → 45%=overshoot×45 → 75%=overshoot×12 → 100%=0` |

`Latched` 的 `1D BlendTree` 是线性的：深度从 `pullStartDepth` 到 `maxPullDistance`，形态键权重从 0 到 100。
形态键本身是 4 帧的（25/50/75/100），所以「深度 → 权重 → 顶点」是一条**折线逼近曲线**，
这就是不加细分也能看到弧形漏斗的原因。

若 `maxPullDistance <= pullStartDepth`（参数配反了），代码会强制把终点设为 `startDepth + 0.001`，
避免除零，但效果会退化成「一拉就满」。

---

## 6. 动画绑定矩阵

`SpsTugAnimBinding.Kind` 决定曲线写到哪里。`RendererPath` / `DriverBonePath` 由
`AnimationUtility.CalculateTransformPath(target, avatarRoot.transform)` 自动计算，后端不需要填。

| Kind | 生产者 | 曲线属性 | 目标类型 | 附加层 |
| :--- | :--- | :--- | :--- | :--- |
| `MaterialProperties` | 路径 A（仅 Unity 内置材质在 Auto 下会用） | `material._SPSPullLatch` / `_SPSDepth` / `_SPSPlugRadius` / `_SPSSignedVel` | `Renderer` 实际类型 | `Tug/Dynamic` 层 |
| `BlendShape` | **路径 B（当前唯一）** | `blendShape.SPS_Tug_Auto_Pull_{NN}` / `blendShape.SPS_Tug_Auto_PushIn_{NN}` | `SkinnedMeshRenderer` | 无 |
| `BoneTransform` | 路径 C（需显式选择） | `m_LocalPosition.z` | `Transform` | 无 |

`Tug/Dynamic` 层（仅 `MaterialProperties` 时生成）：`FreeformCartesian2D` 混合树，
X = `Tug_SPS_PlugRadius`（0.002 ~ 0.08），Y = `Tug_SPS_Velocity`（-0.6 ~ 0.6），
四个角点各一个 `1/120s` 片段，把 `_SPSPlugRadius` 与 `_SPSSignedVel` 写回材质。
**路径 B 不会生成这一层**，所以 `PlugRadius` / `Velocity` 两个参数在路径 B 下只有默认值、没有动画驱动。

---

## 7. Transforming 阶段

```text
for inst in state.Instances:
    RefreshSocketGeometry(inst)                 // MA 之后重新解算一次 Socket 原点/轴向
    backend = SpsTugBackendRouter.Create(inst.ResolvedBackend)
    if (!backend.CanApply(inst, out reason)) → LogError + continue
    backend.Apply(inst, ctx)                    // 必须填写 inst.Binding
    TugAnimatorGenerator.Build(controller, inst) // 读 Binding 写曲线
    inst.Applied = true

for inst in state.Instances:                    // 铁律 #2
    DestroyImmediate(inst.Component)

state.Instances.Clear()                          // 注意：清空后 Optimizing 只能靠扫场景兜底
```

每个实例的失败被 `try/catch` 隔离，不会连带其他实例。
`TransformingDone` 保证同一 `BuildContext` 只跑一次（防止 Preview 与 Build 重复调度）。

## 8. Optimizing 阶段

`SpsTugPipeline.Cleanup` 重新 `GetComponentsInChildren<SpsSocketTugComponent>(true)`，
把任何漏网的组件 `DestroyImmediate`，并打印「清理未处理的组件」警告（出现即说明前面出过异常）。

之所以还要这一步：`Transforming` 里如果 `Apply` 抛异常，虽然组件仍会被销毁，
但若整个 `Transforming` 抛在销毁循环之前，就只有这里能兜住——VRChat SDK 的白名单校验
对非白名单 `MonoBehaviour` 是硬失败，代价太大。

## 9. 与 MA / AAO 的协同

- **Modular Avatar**：`AfterPlugin("nadena.dev.modular-avatar")` 保证我们在网格合并、骨骼合并、
  形态键同步之后才动手，`targetMesh` 引用的已经是最终对象。
- **Avatar Optimizer (AAO)**：它在 `Optimizing` 扫「未被动画引用的形态键 / 无权重骨骼 / 可合并子网格」。
  我们生成的两个形态键**每一条都有动画曲线引用**（`Idle` 里也有，只是值为 0），
  且 `Tug/Pull` 层由 VRCFury 合并进主 FX，所以 AAO 能扫到引用，不会删。
  > 这也是 `Idle` 片段宁可写显式的 0 值曲线、而不是只依赖 `writeDefaultValues` 的务实原因：
  > 「被动画引用」是优化器保留资产最可靠的依据（这是设计取舍，不是对某个具体优化器的断言）。

## 10. 幂等与状态

| 字段 | 作用 |
| :--- | :--- |
| `SpsTugBuildState.GeneratingDone` | 防止 `Generating` 被调度两次时重复建控制器/桥 |
| `SpsTugBuildState.TransformingDone` | 防止重复烘焙（会生成重复形态键） |
| `SpsTugBuildState.AssetContainerPath` | **未使用**（计划用于持久化生成物） |
| `SpsTugBuildState.RendererSocketCount` | **未使用**（计划用于同网格多 Socket 统计） |
| `SpsTugInstance.RendererPathForCurves` | **未使用**（路径由 `AnimationUtility` 现算） |
