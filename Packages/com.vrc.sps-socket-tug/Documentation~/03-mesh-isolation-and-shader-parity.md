# 03. 网格隔离与着色器一致性

> **状态：部分实现。**
> ✅ `Editor/CommonMesh/SubmeshIsolationProcessor.cs`（原地子网格切分）、
> ✅ `Shaders/Templates/Standalone_SpsTug_Tess.shader`（独立细分着色器）、
> ✅ `Editor/Backends/PathA/SpsTugShaderFamilyDetector.cs`（家族识别 + 近似还原）。
> ⛔ Poiyomi 专用适配器、伴生渲染器（`CompanionChildRenderer`）、
> 逐 Pass 注入框架（`syncOutlinePass` / `syncShadowCasterPass`）**未实现**。
> ✅ **lilToon 同源细分适配器已实现**（`LilToonTessShaderGenerator`，见 §4 与 04 文档）：
> 复用 lilToon 自带的细分 Pass，只在 `domain()` 调用原 `vert()` 之前插入形变。

---

## 1. 为什么需要网格隔离（只对路径 A 成立）

路径 B / C **完全不碰材质**（B 改形态键、C 改骨骼权重），所以不存在隔离问题。
只有路径 A 要给「遮罩覆盖的那块面」换一个带 Hull/Domain 的着色器，才必须把这块面
从原 submesh 里**切出来**——否则要么整具身体都被细分（GPU 开销爆炸），
要么叠加一层复制面（Z-Fighting、探针色差、描边重影）。

## 2. 已实现的策略：原地子网格切分（`InPlaceSubmeshSplit`）

```mermaid
flowchart LR
    Orig["原始 Body Mesh<br/>Submesh k"] --> Core["按 Tess &gt; 0.001 标出核心区三角形"]
    Core --> Ring["向外扩一圈共享顶点的邻居<br/>= 安全缓冲环（三顶点遮罩全 0）"]
    Ring --> Remain["写回原 Submesh k：静止区三角形<br/>（原材质保持不变）"]
    Ring --> Tug["追加新 Submesh N：核心区 + 缓冲环<br/>（克隆材质 + 独立细分着色器）"]
```

`SubmeshIsolationProcessor` 的保证：

| 保证 | 实现方式 |
| :--- | :--- |
| **零探针色差** | 同一个 `SkinnedMeshRenderer`、同一 `probeAnchor`、同一 bounds |
| **零重影** | 面是「移走」而不是「复制」，两层不重叠 |
| **零顶点改动** | 只重排索引缓冲，顶点/骨骼权重/形态键一个不动 → 既有动画天然继承 |
| **确定性** | 保持原始三角形顺序，结果可复现 |
| **可诊断** | `SplitPlan.Describe()` 报告「核心 N 面 + 缓冲环 M 面，静止区 K 面」；`BoundaryLeakVertices` 统计 R/G 越出 B 的边界顶点 |
| **可预检** | `HasActiveCoverage(mesh, mask, submesh, out reason)` 在 `CanApply` 阶段就判断「这块 submesh 到底有没有遮罩覆盖」 |

`Apply` 之后会把派生材质追加到 `sharedMaterials` 末尾（必要时补空槽防 Missing Material）。

### 已知的边界瑕疵

- **缓冲环外缘仍可能有一条极窄折痕**：当 `Pinch` 通道比 `Tess` 更大时，
  缓冲环里会出现「遮罩非零但被判定为静止」的顶点。后端会打印
  `遮罩的牵引通道（R/G）扩散到了细分通道（B）之外的 N 个边界顶点上…`。
  处理方式：**让 B 通道范围略大于 R/G**。
- **遮罩铺满整块 submesh** 时会警告「GPU 开销较高」，此时等于整块细分。

## 3. 已实现的着色器：`Hidden/SpsSocketTug/Standalone Tessellated`

`Shaders/Templates/Standalone_SpsTug_Tess.shader`：

| 项 | 内容 |
| :--- | :--- |
| 目标 | `#pragma target 5.0`（Hull/Domain，**需要 DX11**） |
| Pass | `ForwardBase`、`ForwardAdd`、`ShadowCaster`，三者都带 `#pragma hull` + `#pragma domain` |
| 变形实现 | 引用 `SpsSocketTugCore.hlsl` 的数学；域着色器按重心插值求变形位置，并用法线差分重构曲面法线 |
| 遮罩采样 | `_StretchMaskTex`（构建期写入的线性 RGBA 副本），`_MaskChannelMode = 1` |
| 驱动参数 | `_SPSPullLatch` / `_SPSDepth` / `_SPSPlugRadius` / `_SPSSignedVel`（FX 动画曲线写） |
| 静态参数 | `_SocketLocalOrigin` / `_SocketLocalAxis` / `_MaxPullDist` / `_StartPullDepth` / `_FalloffPower` / `_PinchStrength` / `_VelPullFactor` / `_PushInStrength` / `_RefPlugRadius` / `_ScaleByRadius` / `_MaxTessFactor` / `_PhongStrength` |

### 视觉一致性的真实边界

`SpsTugShaderFamilyDetector` 把材质分成 7 类，并给出「能否近似还原」的判断：

| 家族 | `CanMatchVisually` | Auto 是否选路径 A |
| :--- | :--- | :--- |
| `UnityBuiltinOpaque` | ✅ | 是 |
| `UnityBuiltinUnlit` | ✅ | 是 |
| `UnityBuiltinAlpha`（透明/淡入） | ❌ | 否（强选时警告） |
| `LilToon` | ❌ | 否（强选时警告） |
| `Poiyomi` | ❌ | 否（强选时警告） |
| `ThirdParty` | ❌ | 否（强选时警告） |
| `Missing` | ❌ | 否 |

也就是说：**独立着色器只对 Unity 内置不透明/Unlit 做近似还原**。
lilToon 的多层光照、描边、MatCap，Poiyomi 的 Thry 优化器产物，都不可能被一个通用 Toon 着色器复刻——
这是设计上的取舍，而不是实现瑕疵。想保住原材质就走 Auto（会回退路径 B）。

## 4. 未实现的部分（交接清单）

| # | 待办 | 现状 |
| :-- | :--- | :--- |
| I1 | ~~**lilToon 适配器**~~ → **已实现**：`LilToonTessShaderGenerator` 构建期复制 lilToon 的 `Includes/**` + `ltspass_tess_*`/`lts_tess*`，把形变注入 `lil_tessellation.hlsl` 的 `domain()` | ✅ 需显式选择路径 A；缓存位于 `Assets/SpsSocketTug_GeneratedCache/LilToonTess/<hash>/` |
| I2 | **Poiyomi 适配器**：走 Thry 优化器产物 + Pass 级 AST 注入 | ⛔ 未实现，Auto 回退路径 B |
| I2 | **Poiyomi 补丁器**：读锁定后的扁平 `.shader`，文本注入 wrapper + `#pragma target 5.0`，按内容哈希缓存 | ⛔ 只有常量 `PoiyomiPatchedPrefix` |
| I3 | **伴生渲染器**（`CompanionChildRenderer`）：独立 SMR + 9 项渲染对齐（探针锚点共享、bounds 同步、形态键/材质动画同步…） | ⛔ `meshIsolationMode` 无消费者 |
| I4 | **逐 Pass 注入框架**：`syncOutlinePass` / `syncShadowCasterPass` 真正控制「哪些 Pass 注入变形」 | ⛔ 两个字段无消费者（独立着色器自己带 3 个 Pass） |
| I5 | 模式 D1 的 `_VFGridFinal` 扫描头文件 | ⛔ `SpsSocketTugGridScanD1.hlsl` 不存在 |

### 给接手者的提醒

1. **`Domain → 原 vert` 包装器**是对接 lilToon/Poiyomi 的唯一现实路径：不重写 `v2f`/`frag`，
   只在进入原 `vert` 之前把变形后的局部坐标与重构法线塞回去。
2. **描边依赖原 `vert` 里的法线**：若原着色器对法线做了特殊处理（lilToon 的
   `LIL_VERTEX_NORMAL` 系列宏），传进去的法线必须与它期望的空间一致，否则描边外扩方向会错乱。
   这条**没有验证过**，是适配器最大的风险点。
3. **Poiyomi 锁定后的源码结构随版本变化**，文本注入很脆；务必按哈希缓存并准备失败回退到路径 B。
4. 别忘了 `renderQueue` 与 `_Cull` 等渲染状态要抄回派生材质，否则会与身体其他部分排序不一致。
