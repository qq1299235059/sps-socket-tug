# SPS Socket Tug — `com.vrc.sps-socket-tug` v0.9.0

给 VRChat Avatar 的 **VRCFury SPS Socket** 加一层「拔出粘连」：Plug 从洞口拔出时，
周围皮肤被带着拉出一段平滑漏斗，到达阈值后**崩开并回弹**。

全流程 **NDMF 非破坏性构建**：不修改你的 FBX、材质球、FX 控制器，构建结束后配置组件自动销毁，
不会在上传时残留任何非白名单脚本。

> **状态速览（0.9.0）**
> 路径 B（构建期细分 + 形态键）与路径 C（程序化骨骼 + PhysBone）已实现；
> 路径 A（GPU 曲面细分）已实现：`Auto` 只对**Unity 内置不透明/Unlit 材质**自动启用；
> **lilToon 另有「同源细分」适配器**（复用 lilToon 自带细分 Pass，构建期生成 Shader，渲染与原材料 100% 同源），需要手动把后端选成「GPU Shader Tessellation」；
> 其余材质自动回退路径 B（详见 §2 与 §6）。
> 四向 Contact 倾斜**只有接收器与参数，没有倾斜动画层**，因此默认关闭。

---

## 1. 它到底做了什么

对一个 `SkinnedMeshRenderer`（通常是 `Body`）在**构建期**做三件事：

1. **克隆网格**（`Object.Instantiate`），源 FBX 一个字节都不动；
2. 按你给的 **UV 遮罩贴图** 采样每个顶点的权重，用与着色器**同一套公式**
   （`SpsTugDeformationMath` 与 `SpsSocketTugCore.hlsl` 同构）在 CPU 上算出 4 个拉伸阶段，
   烘焙成 **一个 4 帧形态键** `SPS_Tug_Auto_Pull_{NN}`（帧权重 25 / 50 / 75 / 100）
   ＋ **一个 1 帧内陷形态键** `SPS_Tug_Auto_PushIn_{NN}`（用于回弹过冲）；
   - 若开启了局部细分，会先对遮罩区做**红绿共形细分**（无 T 型顶点、无裂缝、不向遮罩外蔓延），
     然后才烘焙形态键；
3. 程序化生成一个 FX 控制器（`Tug/Pull` 层，三态状态机），通过 VRCFury 的 **FullController +
   Inject Parameters** 把 Socket 的实时测量值接进来，由动画驱动形变。

三条后端产出的载体不同：

| 后端 | 形变载体 | 是否碰材质 | 一句话 |
| :--- | :--- | :--- | :--- |
| **路径 A** | hull/domain 细分着色器 + 材质属性动画 | ✅ 克隆材质换 Shader | 最平滑，但只对 Unity 内置材质"像素可比" |
| **路径 B** | 形态键（顶点） | ❌ 完全不碰 | 最稳，任意 Shader 都能用 |
| **路径 C** | 程序化骨骼 + VRCPhysBone | ❌ 完全不碰 | 果冻物理手感，需要显式选择 |

---

## 2. 能力现状（0.9.0 逐项）

| 能力 | 状态 | 说明 |
| :--- | :--- | :--- |
| 路径 B：构建期**局部红绿共形细分** | ✅ 已实现 | `ConformalMeshSubdivider`：边中点按 `(min,max)` 全局共享 → 无 T 型顶点；`levels` 1~3；插值 UV0~UV7 / 法线 / 切线 / 顶点色 / 骨骼权重 / 既有全部形态键帧；带顶点数与形态键内存预算、NaN 自检、`ValidateWatertight` 水密性自检 |
| 路径 B：形态键烘焙 | ✅ 已实现 | 4 帧拉伸 + 1 帧内陷 + 面积加权法线增量 |
| 路径 B：细分默认关闭 | ⚠️ 默认 `buildTimeSubdivLevels = 0` | 打开会**真实增加顶点数与构建时间**；形态键帧多（>60）的网格会自动跳过细分并给中文警告 |
| 路径 C：程序化骨骼 + PhysBone | ✅ 已实现（仅显式选择） | Anchor → Driver → DeformPB → End 四级链、主导父骨骼投票、蒙皮权重非线性剥离、bindpose 扩充、`VRCPhysBone`（Advanced + Immobile=World + 角度限制）、禁抓取/禁摆拍/禁碰撞 |
| 路径 C：四向 Contact 倾斜 | ✅ 已实现（默认关闭） | `enableFourWayContactTilt`（默认 **false**）会生成 4 个 `localOnly` 的 `VRCContactReceiver` 与 `SPS_Tug_Prox{Up,Down,Left,Right}_{id}` 参数，并由动画生成器补两层 `Tug/TiltPitch` / `Tug/TiltYaw`（2D Freeform Cartesian 双线性：俯仰 = (Down−Up)×`maxTiltAngle`，偏航 = (Right−Left)×`maxTiltAngle`），斜拔时漏斗朝离开的一侧倾斜 |
| 路径 A：GPU 硬件细分 | ⚠️ 已实现，**有条件** | 需要 DX11（`#pragma target 5.0` / Hull-Domain）；`Auto` 只对 **Unity 内置不透明 / Unlit** 材质选它；lilToon、Poiyomi、未知第三方、透明材质在 `Auto` 下**一律回退路径 B** |
| 路径 A：lilToon 同源细分适配器 | ✅ 已实现 | 构建期把 lilToon 的 `Shader/Includes/*.hlsl` 与 `ltspass_tess_*` / `lts_tess*` 复制到 `Assets/Generated/SpsSocketTugCache/LilToonTess/<hash>/`，在 `lil_tessellation.hlsl` 的 `domain()` 里、调用原 `vert()` 之前插入形变——**光照/描边/MatCap 全部由 lilToon 原代码执行**，因此与原材质 100% 同源；可在 Inspector「变形模式」页一键清理缓存 |
| 路径 A：Poiyomi 适配器 | ⛔ 未实现 | 只有家族识别与「拒绝 + 回退」逻辑 |
| 路径 A：模式 D1（扫描 `_VFGridFinal`） | ⛔ 未实现 | 枚举与字段存在，无消费者 |
| 自定义 Inspector | ✅ 已实现 | 诊断横幅 + 一键修复 + 高级折叠面板 |
| 一键遮罩烘焙器 | ✅ 已实现 | `Tools ▸ SPS Socket Tug ▸ Mask Baker`：柱面距离 + 拓扑 BFS 泛洪 + 边缘膨胀 + 512/1024 PNG |
| Scene 编辑期预览 | ✅ 已实现 | `Preview Stretch` 滑条 + 遮罩热力图 + 变形线框（仅编辑态，不改网格） |
| `Samples~/QuickStart` | ✅ 已提供 | `SpsSocketTug_QuickStart.prefab` + README |
| 自动化测试 | ✅ 23 个 EditMode 测试 + 7 个菜单自检 | 见 §9 |

---

## 3. 安装要求

| 依赖 | 版本 | 必需性 | 说明 |
| :--- | :--- | :--- | :--- |
| Unity | **2022.3 LTS** | 必需 | `package.json` 声明 `"unity": "2022.3"` |
| VRChat SDK3 Avatars | ≥ 3.7.0（本工程 3.10.6） | 必需 | 提供 `IEditorOnly`、`VRCAvatarDescriptor`、`VRCPhysBone` / `VRCContactReceiver` |
| NDMF（`nadena.dev.ndmf`） | ≥ 1.5.0 | 必需 | 构建管线宿主 |
| **VRCFury**（`com.vrcfury.vrcfury`） | `>= 1.0.0`（含 SPS Socket） | **必需** | 已写入 `package.json` 的 `vpmDependencies`，并在代码中通过 `#if SPS_TUG_HAS_VRCFURY` 保护：缺失时工程仍可零报错编译，并在控制台/校验器给出明确安装指引 |
| Modular Avatar | ≥ 1.10（可选） | 可选 | 插件用 `BeforePlugin` / `AfterPlugin` 与它排时序 |
| lilToon / Poiyomi | 任意 | 可选 | 路径 B / C 完全不碰材质，**不需要**它们 |
| Gesture Manager / Av3Emulator | 任意 | 可选（建议） | Play Mode 里手动驱动 `Tug_SPS_Depth` 做验收 |

安装方式：

- **手动**：把整个 `com.vrc.sps-socket-tug` 文件夹放进工程的 `Packages/` 目录（本工程就是这样用的）。
- **VCC / Package Manager**：可加为本地包或私有源；**本包不会自动拉取 VRCFury**，请自行先装。

安装后确认：

1. 菜单栏出现 `Tools/SPS Socket Tug/` 与 `GameObject/SPS Socket Tug/`；
2. Console 无 `CS0246` 之类编译错误；
3. `Add Component → SPS Socket Tug → SPS Socket Tug` 可用。

---

## 4. 三步快速上手

> 全程**不需要**进 Blender、不需要画权重、不需要改材质。若连遮罩都不想画，用内置烘焙器。

### 第 1 步：挂组件（三种方式任选）

| 方式 | 操作 |
| :--- | :--- |
| **菜单（老手）** | 选中已有 VRCFury `SPS Socket` 物体 → `GameObject ▸ SPS Socket Tug ▸ Add to Selection (添加组件)` |
| **脚手架（新手）** | 选中你的 `Body` 网格 → `GameObject ▸ SPS Socket Tug ▸ Setup on Selected Body`（自动建 Socket + 挂组件 + 填好两个槽，全部走 Undo） |
| **手动** | 选中物体 → `Add Component` → `SPS Socket Tug` |

挂上时 `Reset()` 会把 `targetSpsSocket` 填成当前物体，并在 Avatar 根节点下按名称 `Body`
（找不到则按三角形数量兜底）定位 `SkinnedMeshRenderer`。

### 第 2 步：填三个槽

| 槽位 | 字段 | 填什么 |
| :--- | :--- | :--- |
| ① 目标 SPS Socket | `targetSpsSocket` | 挂有 VRCFury `SPS Socket` 的物体（留空时解析器会沿「自身 → 父链 → 根」查找） |
| ② 目标网格 | `targetMesh` | 要被拉动的 `SkinnedMeshRenderer`，通常叫 `Body` |
| ③ 拉伸遮罩 | `stretchMask` | 灰度图即可（默认只读 R 通道）：白 = 动，黑 = 不动 |

Inspector 顶部横幅会实时告诉你缺什么，并给出对应按钮：
`自动定位 Body`、`选择已有 Socket ▾`、`一键烘焙初始遮罩...`、
`优化源贴图导入设置`、`修复网格 Read/Write`。全部就绪时显示
`✔ 已就绪 | 预计后端：…`。

**不会画遮罩？** 点 `一键烘焙初始遮罩...`（等价于 `Tools ▸ SPS Socket Tug ▸ Mask Baker (遮罩烘焙器)...`）：

- 默认参数：Inner Rim 0.008m、Outer Influence 0.045m、Axial Depth Clip 0.035m、Normal Facing 110°；
- 沿网格**拓扑边**做 BFS 泛洪，只涂与洞口连通的皮肤（大腿内侧/闭合嘴唇/衣服内衬不会被误涂）；
- 输出 512 或 1024 的 RGBA PNG 到 `Assets/SpsTugMasks/`，自动关 sRGB / 关压缩 / 关 Mipmap，
  并自动填进 `stretchMask`。

### 第 3 步：验证

**A. 编辑期（最快）**
选中组件，拖 `Preview Stretch` 滑条：Scene 视图用线框叠加演示当前参数下的漏斗与唇缘；
勾 `Show Mask Heatmap` 可看 R/G/B 通道分布。此过程**不修改网格**。

**B. Play Mode（需要 NDMF 的 Apply on Play 开启）**
用 Gesture Manager 打开 Avatar → `Window ▸ Animation ▸ Animator` → Parameters：

| 把 `Tug_SPS_Depth` 设成 | 预期 |
| :--- | :--- |
| `-0.05` | 进 `Latched`；`SPS_Tug_Auto_Pull_01` 权重随深度上升（路径 B）／`_SPSPullLatch` 变 1（路径 A）／`Driver.localPosition.z` 变大（路径 C） |
| `0.06` | 进 `SnapBounce`，播放约 `snapBackDuration` 的回弹后回 `Idle` |
| `0`（从未低于 -0.03） | 保持 `Idle`，**不应有任何形变** ← 防「未插先吸」 |

> Play Mode 是否应用构建取决于 NDMF 的设置（`Apply on Play`）。若 Params 里看不到
> `Tug_SPS_Depth`，说明本次没有跑管线——改用 VRChat SDK 的 `Build & Test`。

**C. 构建（最终验收）**
`Build & Test` 成功后 Console 每个实例两行：

```text
[SPS Socket Tug] 已接入 Socket「xxx」→ 网格「Body」，后端：BuildTimeSubdivBlendShape，遮罩：512×512。
[SPS Socket Tug] 共形细分完成：层数 2/2，顶点 15234 → 18901，三角形 …
[SPS Socket Tug] 变形资产已生成（…）。
```

正式验收走 `docs/QA_CHECKLIST.md` 的五项测试。

---

## 5. 参数手册（含义 / 安全范围 / 生效情况）

默认值即推荐值。**「生效」一列按 0.9.0 代码逐字段核过**，`—` 表示读了但本路径不产出差异。

### 5.1 架构与通道模式

| 字段 | 取值 | 生效 | 说明 |
| :--- | :--- | :--- | :--- |
| `backendMode` | `Auto` / `Auto (Aggressive)` / `GpuShaderTessellation` / `BuildTimeSubdivBlendShape` / `ProceduralBonePhysBone` | ✅ | 见 §6；`Auto (Aggressive)` = lilToon 也优先走同源细分，失败自动回退 B |
| `targetTrackingMode` | `LocalAxisInjected` / `DirectGridScan3D` | — | 预留（D1 三维扫描未实现） |
| `meshIsolationMode` | `InPlaceSubmeshSplit` / `CompanionChildRenderer` | — | 路径 A 固定使用「原地 Submesh 切分」；伴生渲染器未实现 |
| `maskChannelMode` | `SingleChannelAutoDerive` / `FourChannelRGBA` | ✅ | 四通道：R=牵引 G=唇缘收束 B=细分范围 A=局部刚度 |

### 5.2 几何拉伸与唇缘包裹（`geometry`）

| 字段 | 范围 | 默认 | 生效 | 含义 |
| :--- | :--- | :--- | :--- | :--- |
| `latchEnterDepth` | -0.15 ~ -0.005 | **-0.030** | ✅ | 「实质插入」确认阈值；深度必须**曾经**比它更负才允许进 `Latched`（防未插先吸） |
| `pullStartDepth` | -0.08 ~ 0.02 | **-0.015** | ✅ | 开始产生外拉的深度 |
| `maxPullDistance` | 0.005 ~ 0.15 | **0.045** | ✅ | 粘连极限（Local 单位），超过即脱钩回弹 |
| `falloffPower` | 0.4 ~ 4.0 | **1.65** | ✅ | 漏斗衰减幂次：大 → 只在洞口深凹；小 → 带动大片皮肤 |
| `rimPinchStrength` | 0 ~ 1 | **0.85** | ✅ | 唇缘向 Plug 半径收拢的强度 |
| `scaleByPlugRadius` | bool | true | 路径 A ✅ / 路径 B — | 路径 A 的着色器按实时 `_SPSPlugRadius` 缩放幅度；路径 B 是**烘焙**的，幅度固定按 `referencePlugRadius` 算死 |
| `referencePlugRadius` | 0.005 ~ 0.08 | **0.025** | ✅ | 参考 Plug 半径：决定幅度比例与唇缘收拢目标半径 |
| `entryRadius` | 0.002 ~ 0.06 | **0.012** | — | 目前仅写入 `SpsTugSocketInfo.ReferenceRadiusLocal` 与预览显示 |
| `autoDetectAxisPolarity` | bool | true | ✅ | 用遮罩区顶点平均表面法线与 Socket 轴向比较，反向则自动翻转 |
| `invertOutwardAxis` | bool | false | ✅ | 手动翻转拔出方向 |
| `overrideSocketAxis` | bool | false | ✅ | 打开后用手填原点/轴向，忽略 Socket Transform |
| `localOriginOffset` / `localOutwardAxis` | Vector3 | 0 / +Z | ✅ | 仅 `overrideSocketAxis = true` 时生效 |

**调参顺序**：先 `maxPullDistance`（0.02 ~ 0.06），再 `falloffPower`（1.2 ~ 2.5），
最后 `rimPinchStrength`。`maxPullDistance > 0.12` 会收到「可能拉扯过度穿模」警告；
`maxPullDistance <= |pullStartDepth|` 会收到「几乎不会产生位移」警告。

### 5.3 动力学与回弹（`dynamics`）

| 字段 | 范围 | 默认 | 生效 | 含义 |
| :--- | :--- | :--- | :--- | :--- |
| `enableVelocityFriction` | bool | true | 路径 A ✅ / B、C — | 有符号速度动摩擦（路径 A 的 `Tug/Dynamic` 层） |
| `pushInStrength` | 0 ~ 1 | 0.35 | 路径 A ✅ / 其它 — | 向内推入时的摩擦内陷系数 |
| `velocityPullBoost` | 0 ~ 0.06 | 0.015 | 路径 A ✅ / 其它 — | 速度附加牵引增益 |
| `velocitySmoothing` | 0.02 ~ 0.5 | 0.15 | — | 预留（当前没有 EMA 速度解算层） |
| `snapBackDuration` | 0.03 ~ 0.40 | **0.12** | ✅ | 崩开后回弹时长（秒） |
| `snapOvershootBounce` | 0 ~ 0.8 | **0.35** | ✅ | 过冲幅度（路径 B 表现为 `PushIn` 峰值 ≈ overshoot×45） |

**手感**：`snapBackDuration` 0.08~0.18 像软肉，0.20+ 像果冻；`snapOvershootBounce` 0.2~0.45 足够，
超过 0.6 容易瞬间穿内壁。

### 5.4 细分与 Pass 同步（`tessellation`）

| 字段 | 范围 | 默认 | 生效 | 含义 |
| :--- | :--- | :--- | :--- | :--- |
| `buildTimeSubdivLevels` | 0 ~ 3 | **0（默认关闭）** | 路径 B ✅ | 0 = 不细分；1 = 1 拆 4；2 = 1 拆 16；3 = 1 拆 64（仅在遮罩内）。网格形态键 >60 时自动跳过 |
| `maxTessellationFactor` | 1 ~ 24 | 12 | 路径 A ✅ | GPU 最大细分倍率（静止时恒为 1x） |
| `phongSmoothing` | 0 ~ 1 | 0.35 | 路径 A ✅ | 着色器内的 Phong 曲面圆润度 |
| `autoDetectSubmeshIndex` / `manualSubmeshIndex` | bool / int | true / 0 | 路径 A ✅ / 路径 B — | 路径 A 用它决定「切哪个 submesh」；路径 B 不用（形态键作用于全部顶点） |
| `syncOutlinePass` / `syncShadowCasterPass` | bool | true | 路径 A ✅ | 通过 `Material.SetShaderPassEnabled` 控制派生材质的 `ShadowCaster` / `FORWARD_OUTLINE` / `FORWARD_ADD_OUTLINE` Pass；路径 B/C 由原材质/原 Pass 自然生效，无需该开关 |

> **何时该开细分**：路径 B 下大拉伸（`maxPullDistance` ≥ 0.04）且洞口面数稀疏时，
> 开 `1` 阶就能明显改善轮廓；`2` 阶适合特写。代价是顶点数 ×4/×16 与构建时间。

### 5.5 路径 C 专属（`physBone`）

| 字段 | 范围 | 默认 | 生效 | 含义 |
| :--- | :--- | :--- | :--- | :--- |
| `pull` | 0.1 ~ 1 | 0.72 | ✅ | `VRCPhysBone.pull` |
| `spring` | 0.1 ~ 1 | 0.82 | ✅ | `VRCPhysBone.spring` |
| `stiffness` | 0 ~ 1 | 0.20 | ✅ | `VRCPhysBone.stiffness` |
| `immobile` | 0 ~ 1 | 0.80 | ✅ | `immobileType = World` + 该值，屏蔽跑跳抖动 |
| `enableFourWayContactTilt` | bool | **false** | ⚠️ 半 | 开启只生成 4 个 `localOnly` Receiver 与 `SPS_Tug_Prox*` 参数，**没有倾斜动画层** |
| `maxTiltAngle` | 0 ~ 45 | 22 | ✅ | 用作 `VRCPhysBone.maxAngleX / maxAngleZ`（角度限制） |

其余物理行为固定为安全值：禁抓取 / 禁摆拍 / 禁碰撞（`AdvancedBool.False` +
`PermissionFilter { allowSelf = false, allowOthers = false }`）。

---

## 6. 后端模式

### 6.1 `Auto` 的判定顺序（`SpsTugBackendRouter.Resolve` + `PathA.CanApply`）

```text
若 backendMode 不是 Auto / Auto (Aggressive) → 直接用用户选的（哪怕不推荐）
Auto (Aggressive)：
    路径 A CanApply ? → 是：路径 A（lilToon 走同源细分）；失败 → 回退路径 B
Auto（保守）：
    目标材质属于 lilToon / Poiyomi 家族 ?
        → 是：路径 B（Auto 刻意不替用户做「重编着色器」的决定）
    路径 A CanApply ?
        ├─ 网格可读 / 有材质 / 有遮罩 / 遮罩在目标 submesh 有覆盖
        ├─ 能找到 Shader「Hidden/SpsSocketTug/Standalone Tessellated」（lilToon 则看同源适配器）
        └─ 目标 submesh 材质家族 ∈ {Unity 内置不透明, Unity 内置 Unlit}
        → 是：路径 A
        → 否：路径 B（路径 C 永远不会被 Auto 选中）
```

> **保命设计**：路径 A 现在会**先准备好着色器**（含 lilToon 同源着色器的生成与导入），再去改网格；
> 因此一旦着色器拿不到/生成失败，渲染器还没被动过，管线会**自动回退路径 B** 并打一条中文警告，
> 不会出现「配置了却没变形」的静默失败。

也就是说：**lilToon / Poiyomi / 第三方 / 透明材质在 Auto 下都会走路径 B**，
这是刻意的保守策略。lilToon 用户如果想要「细分级平滑 + 100% 同源光照」，
可以**显式把 Backend 设为 `GPU Shader Tessellation`**：此时会走同源适配器
（复用 lilToon 自带细分 Pass，构建期生成着色器），而不是独立着色器。

### 6.2 五种模式各自的取舍

| 模式 | 0.9.0 实际行为 | 适合谁 |
| :--- | :--- | :--- |
| **Auto** | Unity 内置不透明/Unlit → A；lilToon/Poiyomi/其它 → B | 99% 的人保持默认（最保守、零构建风险） |
| **Auto (Aggressive)** | 只要 `CanApply` 通过就选 A（lilToon 走同源细分）；失败自动回退 B | 想「一条路吃到最平滑」又不想手动调的人 |
| **Path A** | 切分目标 submesh（遮罩核心区 + 一圈零遮罩缓冲环）→ 克隆材质换上细分 Shader（lilToon 用同源适配器，其余用独立着色器）→ 写材质参数 → 用 `_SPSPullLatch/_SPSDepth/_SPSPlugRadius/_SPSSignedVel` 驱动 | Standard / Unlit / lilToon 材质的身体，且系统是 DX11 |
| **Path B** | 可选局部细分 → 烘焙 2 个形态键 → 动画驱动形态键 | 任意材质（lilToon/Poiyomi/加密/冷门），零材质侵入 |
| **Path C** | 建四级骨骼链 + 权重剥离 + `VRCPhysBone` → 动画驱动 `Driver.localPosition.z`（可选四向倾斜层） | 想要「果冻抖动」手感，且接受多 1 根骨骼 + PhysBone 开销 |

> **强选路径 A 但材质是 Poiyomi / 未知第三方 / 透明内置材质**：不会失败，但会收到
> 「无法像素级复刻，可能出现色差，建议改回 Auto」的警告——这是真实风险，不是保守提示。
> lilToon 例外：它走同源细分适配器，渲染与原材料同源。
> 强选路径 A 且平台不支持 DX11 曲面细分时，材质无法正确渲染。

---

## 7. 工作原理（架构）

### 7.1 三阶段时序

```mermaid
flowchart TB
    subgraph Edit["编辑态（不改任何资产）"]
        C["SpsSocketTugComponent<br/>三槽 + 四组高级参数"]
        UI["自定义 Inspector<br/>横幅 / 一键修复 / 烘焙器 / 预览"]
    end

    subgraph Gen["NDMF Generating（BeforePlugin: modular-avatar）"]
        V["SpsTugValidator<br/>校验引用 / UV0 / Read-Write / Socket 类型"]
        R["SpsTugSocketResolver<br/>反射 VRCFuryHapticSocket → 原点 + 外法线 + 极性"]
        M["SpsTugMask.Load<br/>Blit+ReadPixels → 4 通道权重"]
        BR["SpsTugBackendRouter.Resolve"]
        AC["TugAnimatorGenerator.CreateController"]
        VB["VrcFuryBridge.CreateBridge<br/>FullController + 3 条注入"]
        V --> R --> M --> BR --> AC --> VB
    end

    subgraph Tra["NDMF Transforming（AfterPlugin: modular-avatar）"]
        RG["RefreshSocketGeometry<br/>MA 之后重新解算一次坐标"]
        B["Backend.Apply<br/>A:切分+换 Shader / B:细分+形态键 / C:骨骼+PhysBone"]
        A2["TugAnimatorGenerator.Build"]
        D["DestroyImmediate(组件)"]
        RG --> B --> A2 --> D
    end

    subgraph Opt["NDMF Optimizing"]
        CL["SpsTugPipeline.Cleanup"]
    end

    UI --> C
    C --> Gen --> Tra --> Opt
    VB -. "VRCFury 编译 FullController" .-> VF["__sps_depth_local → Tug_SPS_Depth 等"]
    VF --> Opt
```

### 7.2 为什么要分 `Generating` / `Transforming`

- **Generating**：`.BeforePlugin("nadena.dev.modular-avatar")`。此时 Socket 即使躺在未展开的 MA
  预制件里也能被引用；先把 VRCFury `FullController` 与参数注入建好。
- **Transforming**：`.AfterPlugin("nadena.dev.modular-avatar")`。MA 已合并完网格/骨骼，
  再对最终成型的 `Body` 动手；并且**会重新解算一次 Socket 几何**
  （`RefreshSocketGeometry`），避免 MA 移动骨骼后坐标过期。
- **Optimizing**：兜底 `DestroyImmediate` 残留组件。

### 7.3 VRCFury 参数注入

`VrcFuryBridge` 在组件节点下建 `__SpsTug_VF Bridge_{NN}`，挂 VRCFury `FullController`，
写入三条注入：

| VRCFury 源参数 | 我们的参数 | 用途 |
| :--- | :--- | :--- |
| `__sps_depth_local` | `Tug_SPS_Depth` | 状态机条件 + `Latched` 混合树位置 |
| `__sps_plug_radius_local` | `Tug_SPS_PlugRadius` | 路径 A 材质属性（唇缘收口目标半径） |
| `__sps_velocity_local` | `Tug_SPS_Velocity` | 路径 A 材质属性（速度附加牵引） |

默认值 `1` / `0.02` / `0`。`Tug_SPS_*` **不声明为 global param**：VRCFury 会按
`FullController` 所在物体做唯一化重命名（真实 Avatar 构建后可在合并 FX 里看到
`[VFxxx] Tug/Pull` 层与 `VF_xxxxxx_Tug_SPS_Depth` 之类的参数与写入曲线）。

深度符号约定：**负 = 已进入洞口内部，正 = 已拔出到外侧**。

### 7.4 三态迟滞锁存（防「未插先吸」）

```text
                Depth < latchEnterDepth                 Depth > maxPullDistance
   ┌────────┐ ──────────────────────────► ┌───────────┐ ────────────────────────► ┌────────────┐
   │  Idle  │        (0.04s)               │  Latched  │        (0.02s)            │ SnapBounce │
   └────────┘ ◄────────────────────────── └───────────┘ ◄──────────────────────── └────────────┘
        ▲      Depth > maxPull×4（兜底）          ▲        Depth < latchEnterDepth
        │                                        │        （重新插入，0.05s）
        └────────────────────────────────────────┴──── SnapBounce 播完（exitTime 1.0, duration 0）
```

只有**曾经真正插进去**（深度小于负阈值）才会进 `Latched`；只是靠近洞口永远不会触发外拉。

各状态输出（按后端）：

| 状态 | 路径 A | 路径 B | 路径 C |
| :--- | :--- | :--- | :--- |
| `Idle` | `_SPSPullLatch=0`,`_SPSDepth=1` | 两个形态键权重 0 | `Driver.localPosition.z = 0` |
| `Latched` | `Latch=1`，`Depth`/`Radius` 1:1 透传材质 | 1D 混合树按深度把 `Pull` 推到 100 | 1D 混合树把 `Driver.z` 推到 `maxPullDistance` |
| `SnapBounce` | 过冲曲线写回材质 | `Pull` 100→0 + `PushIn` 过冲 | 回弹（脱钩过渡 0 秒，交给 PhysBone 弹） |

### 7.5 三种动画绑定

| `Kind` | 用在哪 | 曲线 |
| :--- | :--- | :--- |
| `MaterialProperties` | 路径 A | `material._SPSPullLatch / _SPSDepth / _SPSPlugRadius / _SPSSignedVel`；另加 `Tug/Dynamic` 层（2D Freeform Cartesian：X=PlugRadius，Y=SignedVelocity） |
| `BlendShape` | 路径 B | `blendShape.SPS_Tug_Auto_Pull_{NN}` / `..._PushIn_{NN}` |
| `BoneTransform` | 路径 C | `m_LocalPosition.z`（目标 `Transform` = `Driver`） |

### 7.6 形变数学（三条路共用同一套公式）

```text
signedDisp = (clamp(depth - pullStartDepth, 0, maxPull) * latch + velTerm) * radiusScale
axial      = axis * signedDisp * pow(smoothstep(0,1,pull), falloffPower * lerp(0.65,2.2,stiffness))
radial     = normalize(rel_perp) * (lerp(r0, targetR, pinchAlpha) - r0)
```

- `stiffness` 来自遮罩 A 通道（单通道模式固定 0.5）；
- `targetR`：路径 A 用实时 `_SPSPlugRadius`；路径 B 烘焙时固定为 `referencePlugRadius`；
- 位移被 `clamp` 在 `[-0.45·maxPull, +1.25·maxPull]`，负值用于回弹内陷。

---

## 8. 性能与 VRChat 性能等级

| 项目 | 路径 B | 路径 C | 路径 A |
| :--- | :--- | :--- | :--- |
| Skinned Mesh Renderer | +0 | +0 | +0 |
| 子网格 / 材质槽 | +0 / +0 | +0 / +0 | **+1 / +1**（新增细分 submesh 与派生材质） |
| 顶点数 | 开细分时 ×4 / ×16 / ×64（仅遮罩区） | +0 | +0 |
| 形态键 | **+2**（`Pull` 4 帧 + `PushIn` 1 帧） | +0 | +0（改为材质属性动画） |
| 骨骼 / Transform | +0 | **+4 个 Transform**（其中 1 个写入 `renderer.bones`） | +0 |
| PhysBone / Contact | +0 | +1 PhysBone（可选 +4 Receiver） | +0 |
| FX 层 | +1（`Tug/Pull`） | +1 | **+2**（`Tug/Pull` + `Tug/Dynamic`） |
| Animator 参数 | +3 | +3 | +3 |
| 运行时 CPU 脚本 | 0（`Runtime/` 只有构建期销毁的配置组件） | 0 | 0 |

**结论**

- 路径 B：除 2 个形态键外几乎零成本；开细分后顶点数上升，注意 perf rank 的「Triangles」项。
- 路径 C：多 1 根参与蒙皮的骨骼 + 1 个 PhysBone（VRChat 的 PhysBone 计算会体现为
  「PhysBone Components」与 CPU 开销），换手感的代价。
- 路径 A：仅对局部 submesh 开细分（静止时 1x），但会多一个材质槽 + 多一层 `Tug/Dynamic`，
  且细分着色器只在遮罩区激活，**不会**给整具身体增加面数。

三个参数都会影响 perf rank：形态键数、骨骼数、材质槽数。改完建议看一次
VRChat SDK 的 Performance 面板。

---

## 9. 排错（Troubleshooting）

日志前缀 `[SPS Socket Tug]`；细分/水体自检用 `[SPS Tug]`。

| 现象 / 日志 | 原因 | 处理 |
| :--- | :--- | :--- |
| `未找到 VRCFury SPS Socket 组件…` | `targetSpsSocket` 空且自身/父链/根都没有 Socket | 用横幅的 `选择已有 Socket ▾`，或手动指定 |
| `网格「x」没有开启 Read/Write Enabled` | 构架期要读顶点/索引 | 横幅点 `修复网格 Read/Write`，或 FBX → Model → 勾 Read/Write |
| `网格「x」缺少 UV0` | 无 UV0 无法采样遮罩 | 建模软件展 UV 后重导 |
| `遮罩「x」全黑…` | R/G/B 全为 0 | 重新画/烘焙遮罩 |
| `只绘制了 B（细分缓冲）通道…` | 四通道只画了 B | 补 R（牵引）与 G（唇缘） |
| `网格「x」含 N 个形态键…已自动跳过细分` | 形态键 >60，细分会让构建时间与内存暴涨 | 正常现象；位移仍正确，只是轮廓精度受限 |
| `共形细分已跳过（…）` | 缺法线 / 缺 UV0 / 骨骼权重读取失败 / 不是三角形拓扑 | 按括号里的原因修网格；不影响其它功能 |
| `共形细分在第 N 层提前停止：…` | 顶点预算（200 万）或形态键内存（900MB）超限 | 降低 `buildTimeSubdivLevels` |
| `遮罩覆盖了整个 Submesh…` | 遮罩铺满整块，会全块细分 | 缩小遮罩范围 |
| `遮罩的牵引通道（R/G）扩散到了细分通道（B）之外…` | 切分接缝可能有一条极窄折痕 | 让 B 范围略大于 R/G |
| `路径 A 已在本次构建中被禁用…自动改走路径 B` | `PathAImplemented` 被熔断或 Shader 缺失 | 确认 `Shaders/Templates` 正常导入；或就用 Auto |
| `检测到 lilToon 材质…Auto 模式推荐路径 B` | Auto 刻意不给 lilToon 做自动细分 | 保持 Auto（零材质侵入）；或显式选路径 A 使用 lilToon 同源细分 |
| `已生成 lilToon 同源细分着色器「Hidden/SpsSocketTug/LilTess_…」` | 正常日志：构建期已在 `Assets/Generated/SpsSocketTugCache/LilToonTess/<hash>/` 生成同源细分 Shader | 无需处理；可在 Inspector「变形模式」页点击「清理着色器缓存」或安全删除，下次构建会自动重建 |
| `lilToon 同源细分着色器生成失败，退回独立细分着色器…` | lilToon 版本缺少 `lts_tess*`、磁盘权限、或导入被中断 | 看同条日志里的原因；确认 `Packages/jp.lilxyzw.liltoon/Shader/lts_tess*.shader` 存在 |
| `已强制使用路径 A，但…无法像素级复刻…` | 你强选了 A 且材质是 Poiyomi / 未知第三方（没有同源适配器） | 接受近似外观，或改回 Auto |
| `路径 C 尚未在当前版本启用` | `PathCImplemented` 被置 false | 用 Auto / B，或检查是否被外部改写 |
| 路径 C 生成了骨骼但视口没变化 | `Driver` 没被动画驱动 / 权重剥离为 0 | 看 Console 里 `路径 C 已生成：…权重剥离 N 个顶点`；N 为 0 说明网格缺蒙皮数据 |
| Play Mode 没有 `Tug_SPS_Depth` 参数 | 本次没跑管线（NDMF `Apply on Play` 未开） | 开 NDMF Apply on Play，或用 `Build & Test` |
| `Inject Parameters 数量不是 3`（自检） | VRCFury 版本 API 变化 / 找不到 owner | 跑 Smoke Test 看详情；确认 VRCFury 版本 |

### 自检工具（菜单 `Tools ▸ SPS Socket Tug`）

| 菜单项 | 作用 |
| :--- | :--- |
| `Run Integration Smoke Test` | 内存里搭最小 Avatar（20×20 网格 + Socket + 组件），跑 `AvatarProcessor.ProcessAvatar`；断言组件被清除、两个形态键存在且 `Pull` ≥4 帧、中心有位移而边缘收敛为 0、桥接与 3 条注入存在、状态机三态齐全 |
| `Run Real-Avatar Integration Test (VRCFury build)` | 克隆场景内 Avatar → 临时加 Socket + 组件 → 跑完整 `VRCBuildPipelineCallbacks.OnPreprocessAvatar` → 检查合并 FX 里仍有 `Tug/Pull`、`Tug_SPS_*` 参数与写入曲线 |
| `Run Path C Bone Test` | 验证路径 C：骨骼链生成、`bones`/`bindposes` 扩充、权重剥离、PhysBone 配置 |
| `Run Conformal Subdivision Test` | 验证红绿共形细分：顶点/索引合法性、无 T 型顶点、既有形态键帧完整性 |
| `Run Path A Tessellation Test` | 走真实 NDMF 构建，验证原地子网格切分、派生材质确实绑定到内置细分着色器、材质参数写入正确 |
| `Run lilToon Same-Source Tessellation Test` | 用真实 lilToon 材质走路径 A：生成同源细分 Shader → 校验缓存结构、wrapper 与 pass 着色器 0 编译报错、材质参数与遮罩已写入（并额外覆盖 Cutout/Transparent Outline 变体） |
| `Run Mask Durability Test` | 校验路径 A 派生材质的 `_StretchMaskTex` 是否已持久化为资产（RGBA32 / 无 Mipmap）——这是「完全不形变却无报错」的典型根因 |
| `Run VRCFury Full-Build Test` | 自建最小 Avatar → 走真实 `VRCBuildPipelineCallbacks.OnPreprocessAvatar`（NDMF + 我们 + VRCFury 全链）→ 断言合并 FX 里有 `Tug/Pull`、`Tug_SPS_*`、注入写入曲线与形态键曲线。**这是「Socket 实时数据 → 本工具参数」唯一的端到端验证** |
| `Run All Integration Tests (batch)` | 依次跑上面 7 个集成自检；支持 `-executeMethod ...SpsTugBatchRunner.RunAll` 在 batchmode 中返回退出码 |
| `Render Visual Preview (before/after)` | 用「带洞球壳」渲染形态键 0% 与 100% 两张 PNG 到 `Assets/SpsSocketTug_Demo/`，肉眼确认漏斗弧度与唇缘收口 |

> 逐条说明、预期日志与失败处置见工程根 **`docs/TESTING_GUIDE.md`**。
| `Mask Baker (遮罩烘焙器)...` | 打开遮罩烘焙窗口 |
| `Auto-fill Selected Components (自动填充三要素)` | 对选中组件跑 `AutoWire` |
| `QuickStart 使用指南` | 三步指南 + 定位样例 |
| `Find Avatars Missing Mask` | 扫场景，列出没指定遮罩的组件 |

另有 **Unity Test Runner → EditMode**：`Vrc.SpsSocketTug.Editor.Tests` 共 **23 个测试**
（`DeformationMathTests` 8、`MaskTests` 4、`TugAnimatorGeneratorTests` 5、`PipelineTests` 1）。

---

## 10. 文件结构

```text
Packages/com.vrc.sps-socket-tug/
├── package.json                                  # v0.9.0；unity 2022.3；samples 指向 Samples~/QuickStart
├── README.md / CHANGELOG.md / LICENSE.md
├── Documentation~/                              # 手册（7 篇 + 索引，不参与编译）
├── Runtime/
│   ├── Vrc.SpsSocketTug.Runtime.asmdef          # 只引用 VRC.SDKBase
│   └── Components/SpsSocketTugComponent.cs      # IEditorOnly 配置组件（构建期销毁）
├── Editor/
│   ├── Vrc.SpsSocketTug.Editor.asmdef
│   ├── AssemblyInfo.cs
│   ├── Core/
│   │   ├── SpsTugInstance.cs / SpsTugBuildState.cs
│   │   ├── SpsTugMask.cs                        # 解码 + HasActiveArea / HasPullArea（懒加载线性贴图）
│   │   ├── SpsTugSocketResolver.cs              # 反射解析 + 自动极性
│   │   ├── SpsTugMeshUtil.cs
│   │   └── SpsTugDeformationMath.cs             # 与 HLSL 同构
│   ├── Backends/
│   │   ├── ISpsTugBackend.cs                    # 接口 + Auto 路由（lilToon/Poiyomi 保守回退 B）
│   │   ├── PathA/PathA_GpuTessellationBackend.cs    # ✅ 切分 + 派生材质 + 参数写入
│   │   ├── PathA/LilToonTessShaderGenerator.cs      # ✅ lilToon 同源细分着色器生成器（内容寻址缓存）
│   │   ├── PathA/SpsTugShaderFamilyDetector.cs      # 家族识别 + 近似还原策略
│   │   ├── PathB/ConformalMeshSubdivider.cs         # ✅ 红绿共形细分 + 预算 + 水密自检
│   │   ├── PathB/ConformalBoneWeights.cs            # ✅ NativeArray 骨骼权重插值
│   │   ├── PathB/ProceduralBlendShapeBaker.cs       # ✅ 4+1 帧形态键 + 法线增量
│   │   ├── PathB/PathB_SubdivBlendShapeBackend.cs   # ✅
│   │   ├── PathC/PathC_ProceduralBoneBackend.cs     # ✅
│   │   └── PathC/ProceduralBoneRigBuilder.cs        # ✅ 四级链 / 权重剥离 / PhysBone / 四向 Contact
│   ├── CommonMesh/SubmeshIsolationProcessor.cs      # ✅ 原地 Submesh 切分（核心区 + 缓冲环）
│   ├── VrcFuryInterop/TugAnimatorGenerator.cs       # 三态锁存 + 三种绑定 + Tug/Dynamic
│   ├── VrcFuryInterop/VrcFuryBridge.cs              # FullController + 3 条注入
│   ├── Plugin/SpsSocketTugPlugin.cs / SpsTugPipeline.cs / SpsTugValidator.cs
│   ├── UI/SpsSocketTugEditor.cs                     # 自定义 Inspector（横幅/修复/预览）
│   ├── UI/SpsTugScenePreview.cs                     # 编辑期线框预览 + 热力图
│   ├── UI/QuickRingMaskBakerWindow.cs / SpsTugMaskBakerUtil.cs
│   ├── UI/SpsSocketTugMenu.cs / SpsTugUiUtil.cs
│   ├── Tools/SpsTugQuickSetup.cs                    # GameObject 菜单脚手架
│   └── Tests/                                       # 8 个菜单自检（含 lilToon / 遮罩持久化 / VRCFury 全链 / 一键 batch）+ EditMode/ 23 个测试
├── Shaders/
│   ├── Includes/SpsSocketTugCore.hlsl               # 共享数学库（含单点求值版，供 lilToon 注入点复用）
│   ├── Templates/Standalone_SpsTug_Tess.shader      # ✅ Hidden/SpsSocketTug/Standalone Tessellated
│   └── Templates/LilToon/                           # ✅ lilToon 同源细分用的属性块与形变头文件模板
└── Samples~/QuickStart/                             # README.md + SpsSocketTug_QuickStart.prefab
```

> 构建产物（不随包发布，建议加入工程 `.gitignore`）：
> ```gitignore
> Assets/Generated/SpsSocketTugCache/
> Assets/Generated/SpsSocketTugCache.meta
> ```
> （lilToon / Poiyomi 同源细分着色器缓存，可在 Inspector「变形模式 → 清理着色器缓存」一键清理，下次构建自动按需重建。）

---

## 11. 文档与验收

| 文档 | 位置 | 内容 |
| :--- | :--- | :--- |
| 5 分钟上手 | 工程根 `docs/QUICKSTART.md` | 从零到 Play Mode / Build 看到形变 |
| 验收清单 | 工程根 `docs/QA_CHECKLIST.md` | 五项验收测试（可勾选 + 失败对策） |
| 已知限制 | 工程根 `docs/KNOWN_LIMITATIONS.md` | 精确到「为什么」与「怎么绕」 |
| 设计手册 | 本包 `Documentation~/index.md` | 架构 / 交互 / 管线 / 网格隔离 / 路径 A / B / C |
| 内部契约 | 工程根 `docs/INTERNAL_CONTRACT.md` | 并行开发用的 API 与文件所有权 |

---

## 12. 许可

MIT，版权归 **SPS Socket Tug contributors**。见 [LICENSE.md](LICENSE.md)。

“VRChat”、“VRCFury”、“lilToon”、“Poiyomi”、“Modular Avatar” 均为各自权利人商标，本包与其无隶属关系。
