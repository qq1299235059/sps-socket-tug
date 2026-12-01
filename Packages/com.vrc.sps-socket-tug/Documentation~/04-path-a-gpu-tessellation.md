# 04. 路径 A：GPU 硬件曲面细分

> **状态：已实现，但对材质家族有条件。**
> `PathAImplemented = true`，`Apply` 走完整流程（切分 → 派生材质 → 换 Shader → 写参数 → 填绑定）。
> **Auto 只对 Unity 内置不透明 / Unlit 材质选它**；lilToon / Poiyomi / 第三方 / 透明材质
> 在 Auto 下被拒绝并回退路径 B（保守策略：不替用户承担重编着色器的风险）。
>
> **lilToon 已有「同源细分」适配器**（`LilToonTessShaderGenerator`）：用户显式选
> `GPU Shader Tessellation` 时，构建期会把 lilToon 的 `Shader/Includes/**` 与 `ltspass_tess_*` 复制到
> `Assets/SpsSocketTug_GeneratedCache/LilToonTess/<hash>/`，只把形变插进 `lil_tessellation.hlsl` 的
> `domain()`（调用原 `vert()` 之前），因此光照/描边/MatCap 仍由 lilToon 原代码执行 → 与原材质同源。
> Poiyomi 与未知第三方仍只有「拒绝 + 回退」。

---

## 1. 执行流程（`PathA_GpuTessellationBackend.Apply`）

```text
1. 克隆网格（Object.Instantiate）                     ← 源 FBX 零改动
2. SubmeshIsolationProcessor.BuildPlan(mesh, mask, submeshIndex)
   ├─ 核心区：Tess > 0.001 的三角形
   ├─ 缓冲环：与核心区共享顶点的邻居（三顶点遮罩全 0）
   └─ 失败 → 销毁克隆网格并抛异常
3. SubmeshIsolationProcessor.Apply(mesh, plan) → 得到新的 submesh 索引
   ├─ 若静止区为 0 面 → 警告「整块细分，GPU 开销较高」
   └─ 若 BoundaryLeakVertices > 0 → 警告「接缝可能有一条极窄折痕」
4. new Material(sourceMaterial)                        ← 100% 属性拷贝
   shader = Shader.Find("Hidden/SpsSocketTug/Standalone Tessellated")
   SpsTugShaderFamilyDetector.CopyVisualProperties(...)  ← 跨家族属性迁移
   SpsTugShaderFamilyDetector.ApplyProfile(...)          ← 渲染状态/关键字
   WriteDeformationProperties(...)                        ← 遮罩 + Socket 轴向 + 全部几何参数
5. 材质槽按需补齐（requiredSlots = max(materials.Length, mesh.subMeshCount)）
   newMaterials[tugSubmeshIndex] = tugMaterial
6. ctx.AssetSaver.SaveAsset(mesh / tugMaterial / mask.LinearTexture)   ← 尽力持久化
7. renderer.sharedMesh / sharedMaterials = 新值
8. Binding = { Kind = MaterialProperties, VelocityEnabled, RadiusEnabled }
9. PathAImplemented = true（一切就绪后才允许 Auto 继续选它）
```

### `CanApply` 的完整检查顺序

1. `inst != null`；2. `PathAImplemented`（熔断开关）；
3. 渲染器与 `sharedMesh` 非空；4. 网格可读（`Read/Write Enabled`）；
5. 遮罩已解码；6. 渲染器有材质；7. 目标 submesh 的材质非空、Shader 非空；
8. 能找到 `Hidden/SpsSocketTug/Standalone Tessellated`；
9. `SubmeshIsolationProcessor.HasActiveCoverage`（遮罩在这块 submesh 上真的有覆盖）；
10. **材质家族判定**：

| 家族 | Auto（未强选） | 强选（`backendMode = GpuShaderTessellation`） |
| :--- | :--- | :--- |
| `UnityBuiltinOpaque` / `UnityBuiltinUnlit` | ✅ 通过 | ✅ 通过 |
| `UnityBuiltinAlpha` | ❌ 拒绝（无法还原混合方式） | ⚠️ 放行 + 警告「最终效果为近似值」 |
| `LilToon` / `Poiyomi` | ❌ 拒绝（建议路径 B） | ⚠️ 放行 + 警告「无法像素级复刻，可能出现可见色差」 |
| `ThirdParty` | ❌ 拒绝 | ⚠️ 放行 + 警告「只能近似还原」 |
| `Missing` | ❌ 拒绝 | ❌ 拒绝 |

拒绝时 `CanApply` 会返回中文原因，Auto 因而回退路径 B——**这是设计行为，不是失败**。

---

## 2. 材质参数

构建期写入的静态参数（若材质有该属性）：

| 参数 | 来源 |
| :--- | :--- |
| `_StretchMaskTex` | `mask.LinearTexture`（构建期生成的线性 RGBA 副本，懒加载） |
| `_SocketLocalOrigin` / `_SocketLocalAxis` | `SpsTugSocketInfo`（渲染器局部空间） |
| `_MaxPullDist` / `_StartPullDepth` / `_FalloffPower` / `_PinchStrength` | `geometry` |
| `_VelPullFactor` / `_PushInStrength` | `dynamics` |
| `_RefPlugRadius` / `_ScaleByRadius` | `geometry` |
| `_MaxTessFactor` / `_PhongStrength` | `tessellation` |
| `_MaskChannelMode` | 固定 `1`（线性副本已是解码后的语义，绝不能再按单通道推导） |
| `_SPSPullLatch`=0 / `_SPSDepth`=1 / `_SPSPlugRadius`=ref / `_SPSSignedVel`=0 | 动态参数的初始值，随后由 FX 曲线接管 |

运行时由 `TugAnimatorGenerator` 的 `MaterialProperties` 分支驱动：

- `Tug/Pull` 层：`_SPSPullLatch`、`_SPSDepth` 随深度变化；
- `Tug/Dynamic` 层（**仅路径 A 生成**）：2D Freeform Cartesian（X = `Tug_SPS_PlugRadius` 0.002~0.08，
  Y = `Tug_SPS_Velocity` -0.6~0.6）把半径与有符号速度透传进 `_SPSPlugRadius` / `_SPSSignedVel`。

因此**只有路径 A** 能做到「按 Plug 粗细自适应幅度」「随抽拔速度附加牵引」。

---

## 3. 着色器

`Shaders/Templates/Standalone_SpsTug_Tess.shader`（`Hidden/SpsSocketTug/Standalone Tessellated`）：

| 项 | 内容 |
| :--- | :--- |
| 目标 | `#pragma target 5.0` → **需要 DX11** |
| Pass | `ForwardBase`、`ForwardAdd`、`ShadowCaster`，全部带 `#pragma hull` + `#pragma domain` |
| 细分因子 | 对称边均值（相邻 patch 逐位一致）→ 不裂缝 |
| 静止行为 | `activeSignal ≈ 0` 时细分因子为 1（零额外开销） |
| 法线 | 重心有限差分重构 + 与插值法线的点积符号保护 |
| 立体渲染 | `UNITY_VERTEX_OUTPUT_STEREO` / `UNITY_SETUP_INSTANCE_ID` 链路完整 |

**多 Pass 一致性**：三个 Pass 都用 `fractional_odd` 分区 + 同一套对称因子，
所以点光源（`ForwardAdd`）与阴影（`ShadowCaster`）与主光在深度上完全重合，不会重影/脱影。

**自检**：`Tools ▸ SPS Socket Tug ▸ Run Path A Tessellation Test` 会走真实 NDMF 构建，
断言「原地子网格切分完成、派生材质确实绑定到 `Hidden/SpsSocketTug/Standalone Tessellated`、
材质参数写入正确」。

**缺失**：`Meta`（光照烘焙）Pass 未注入（角色不参与静态烘焙，通常无影响）；
Poiyomi 的额外 Pass 没有对应适配器。

**lilToon 同源细分**（`LilToonTessShaderGenerator`，需显式选择路径 A）：
构建期复制 lilToon 的整个 `Shader/Includes/**`（含 `VRC Light Volumes/` 子目录，约 600 KB）到内容寻址缓存，
把形变注入 `lil_tessellation.hlsl` 的 `domain()`（`return vert(output);` 之前），并把 wrapper 的
`UsePass "Hidden/ltspass_tess_*"` 改指向缓存里的 pass 副本；wrapper 的 `Properties` 追加我们的一组属性。
生成器版本、lilToon 版本、核心 HLSL 哈希共同决定缓存目录名，改代码会自动换新目录。
**自检**：`Tools ▸ SPS Socket Tug ▸ Run lilToon Same-Source Tessellation Test`
（或 `-executeMethod ...SpsTugLilToonAdapterTest.RunBatch`），已实测 wrapper 与 pass 着色器均 0 条编译报错。

---

## 4. 已知限制（必读）

| # | 限制 | 影响 | 绕法 |
| :-- | :--- | :--- | :--- |
| A1 | **需要 DX11 及 Hull/Domain 支持** | 平台不支持时该材质无法正确渲染（没有运行时降级） | 改回 Auto / 路径 B |
| A2 | **Unity 内置材质只是近似一致** | 独立着色器没有法线贴图/GI/反射探针，Standard 材质强选会有轻微色差 | 保持 Auto（内置不透明走 A，其余走 B）；或用 lilToon 同源适配器 |
| A3 | **透明/淡入材质不支持** | `UnityBuiltinAlpha` 在 Auto 下被拒绝；强选只是近似 | 路径 B |
| A4 | **遮罩铺满整块 = 全块细分** | GPU 开销高 | 把遮罩画成局部区域 |
| A5 | **R/G 溢出 B 时接缝有窄折痕** | 切分边界可见细线 | 让 B 范围略大于 R/G |
| A6 | **材质槽 +1** | 渲染器材质数增加，perf rank 的材质项可能变化 | 仅对需要细分的 Socket 使用 |
| A7 | **`syncOutlinePass` / `syncShadowCasterPass` 无消费者** | 无法逐 Pass 控制注入范围 | 目前由独立着色器固定处理 3 个 Pass |
| A8 | **模式 D1 未实现** | `targetTrackingMode` 切到 `DirectGridScan3D` 无效果 | 保持 `LocalAxisInjected` |
| A9 | `_SPSPullLatch` 的负过冲依赖曲线插值 | 过冲幅度受 45%/75% 关键帧限制 | 调 `snapOvershootBounce` |
| A10 | 派生材质与网格通过 `AssetSaver` 持久化，失败仅警告 | 极端情况下产物是内存对象 | 看 Console 的「资产持久化失败」警告 |

---

## 5. 与设计文档的差异（诚实记录）

- 设计里承诺的「lilToon / Poiyomi 像素级一致」，**lilToon 侧已通过「同源细分适配器」实现**
  （复用 lilToon 自己的细分 Pass，只在 domain 插一句形变）；**Poiyomi 侧没有实现**，仍然只有「拒绝 + 回退」。
- 设计里的「伴生渲染器 + 9 项对齐协议」没有实现，只有原地切分。
- 设计里的模式 D1（`_VFGridFinal` 三维扫描 + 40° 圆锥钳制）没有实现。
- `Shaders/Includes/SpsSocketTugCore.hlsl` 是共享数学库：独立着色器与 lilToon 同源细分都 `#include` 它
  （lilToon 侧通过缓存目录里的 `SpsTugLilToonDeform.hlsl` 桥接）。
