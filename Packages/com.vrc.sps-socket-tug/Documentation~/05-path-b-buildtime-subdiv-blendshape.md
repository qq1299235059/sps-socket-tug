# 05. 路径 B：构建期共形细分 + 形态键烘焙

> **状态：已实现。** 局部红绿共形细分（`ConformalMeshSubdivider` + `ConformalBoneWeights`）
> 与形态键烘焙（`ProceduralBlendShapeBaker`）都在产线上。
> `buildTimeSubdivLevels` **默认 0（关闭）**；形态键 >60 的网格会**自动跳过细分**。

---

## 1. 为什么需要局部细分

形态键只能在**已有顶点**上做线性插值。洞口周围面数稀疏时，大拉伸会露出多边形折线轮廓。
局部细分把遮罩区的三角形加密，让弧形漏斗有足够顶点可插值——同时**不动遮罩外的拓扑**，
所以面数开销只与遮罩面积成正比。

问题是：遮罩内细分、遮罩外不细分，交界边上多出来的中点会形成 **T 型顶点**，
蒙皮一动就裂。解法是 **红绿共形细分**：

```mermaid
flowchart LR
    S1["1. 分类<br/>任一顶点 UV0 的 Tess &gt; 0.01 → 红色（活动）"] --> S2["2. 边中点<br/>红色三角的 3 条边各取中点<br/>键 = (minIndex,maxIndex) 全局共享"]
    S2 --> S3["3. 红色 1 拆 4<br/>保持原绕序"]
    S3 --> S4["4. 绿色缝合<br/>被波及 1 条边 → 1 拆 2<br/>被波及 2 条边 → 1 拆 3"]
    S4 --> S5["5. 逐层重复<br/>只有红色子三角形继续下一层"]
```

**关键不变量**

1. 边中点按 `(minIndex, maxIndex)` 全局共享 → 相邻三角形复用同一个顶点 → **不可能出现 T 型顶点**；
2. 绿色三角形**永不**升级为红色 → 细分范围严格贴合遮罩，不会逐层向外蔓延；
3. 子三角形继承父三角形的 submesh 归属 → **绝不跨 submesh 合并**；
4. 非三角形拓扑（Lines/Points）不参与细分，原样保留（索引被夹到合法范围）。

---

## 2. 实际实现（`ConformalMeshSubdivider`）

### 2.1 可调常量

| 常量 | 值 | 含义 |
| :--- | :--- | :--- |
| `TessActiveThreshold` | 0.01 | 三角形任一顶点 `SampleTess > 0.01` 即判为红色 |
| `PhongRoundingBlend` | 0.25 | 新顶点位置在「线性中点」与「切平面投影均值」之间的混合比例 |
| `MaxLevels` | 3 | 层数上限（对应 `buildTimeSubdivLevels` 的 `[Range(0,3)]`） |
| `MaxVertexBudget` | 2,000,000 | 细分后顶点数上限，超过则**提前停止**并给原因 |
| `MaxBlendShapeBytes` | 900 MB | 需要保留的形态键数据上限，超过同样提前停止 |
| `UvChannelCount` | 8 | 同步插值的 UV 通道数（UV0~UV7） |

### 2.2 前置条件（缺一不可，否则跳过并警告）

| 条件 | 失败时的日志 |
| :--- | :--- |
| 能读 `mesh.vertices` | `共形细分已跳过（无法读取顶点位置（网格可能未勾选 Read/Write Enabled）…）` |
| 有 `normals` 且长度一致 | `…（网格缺少法线（normal）通道，无法按契约插值法线）` |
| 有 `uv`（UV0） | `…（网格缺少 UV0 通道，无法按遮罩分类三角形）` |
| 有可读骨骼权重 | `…（读取骨骼权重失败（…））`，或写回准备失败 |
| 有可用三角形 | `…（网格中没有可用的三角形…）` |
| 遮罩在 UV0 上确实命中 | `共形细分已跳过：遮罩 Tess 通道在 UV0 上没有超过阈值 0.01 的区域，保留原始拓扑。` |

> 切线（tangents）是**可选**的：没有就跳过切线插值；顶点色、UV1~UV7 同理。

### 2.3 每个新顶点插值什么

| 流 | 规则 |
| :--- | :--- |
| position | 线性中点；若中点 UV 处 `Tess > 0.01`，混入 25% 的双端切平面投影均值（Phong 圆润） |
| normal | 两端法线相加后归一化（退化则回退） |
| tangent | xyz 线性平均 → 对新法线做 Gram-Schmidt → 归一化；`w` 沿用起点端点 |
| UV0~UV7 | 逐通道线性平均（只处理源网格存在的通道） |
| color | RGBA 逐分量平均 |
| 骨骼权重 | `ConformalBoneWeights`：同 `boneIndex` 求和 → 取前 4 → 归一化到 1（走 `GetAllBoneWeights`/`GetBonesPerVertex`，支持可变骨骼数） |
| 既有形态键 | 每一帧的 `deltaVertices`/`deltaNormals`/`deltaTangents` 都线性插值扩展；全零切线增量降为 `null` 省内存 |

### 2.4 写回顺序（顺序错了会坏数据）

```text
1. 顶点数 > 65535 → indexFormat = UInt32
2. ClearBlendShapes()                      ← 必须在改顶点数之前，否则长度冲突
3. SetVertices → 骨骼权重 → SetNormals → SetTangents → SetUVs(0..7) → SetColors
4. 顶点数 ≤ 65535 → indexFormat = UInt16
5. subMeshCount 与逐 submesh SetIndices（保持原拓扑类型）
6. 逐帧 AddBlendShapeFrame 重建既有形态键
7. RecalculateBounds()
```

整个写回被包在 `try/finally` 里，骨骼权重的 `NativeArray` 载荷一定会 `Dispose`。

### 2.5 自检 `ValidateWatertight(mesh, out error)`

检查四项：索引越界、从未被使用的顶点、非流形边（被 >2 个三角形共享）、
**边界边（只被 1 个三角形使用）**。

> ⚠️ **开放曲面必然"不合格"**：带眼/嘴开孔的身体网格本身就有边界边，
> 此时返回 false 并单独报告边界边数量——这是正常现象，不代表细分出错。
> 闭合网格（如独立的口腔内壁）才应该要求完全水密。

### 2.6 形态键过多时的保护

`PathB_SubdivBlendShapeBackend` 在细分前检查 `mesh.blendShapeCount`：

```
> 60 → 跳过细分
       警告：网格「x」含 N 个形态键，局部细分会显著增加构建时间与内存，
             已自动跳过细分（位移仍然正确，只是轮廓精度受原始面数限制）。
```

原因：细分要把**每一帧**形态键都复制并插值一遍，60 帧 × 新增顶点 × 3 种增量是内存杀手。

---

## 3. 形态键烘焙（`ProceduralBlendShapeBaker`）

细分之后（或未细分时）照旧烘焙：

| 产物 | 帧 | 内容 |
| :--- | :--- | :--- |
| `SPS_Tug_Auto_Pull_{NN}` | 4 帧（25/50/75/100） | 深度从 `pullStartDepth` 插到 `maxPullDistance`，`latch = 1` |
| `SPS_Tug_Auto_PushIn_{NN}` | 1 帧（100） | `latch = -0.45`，用于回弹过冲的向内微陷 |

- 未受影响顶点（`Pull` 与 `Pinch` 都 ≤ 1e-4）写入**精确 `Vector3.zero`** → 交界处位移恒为 0；
- `deltaNormals` 用变形后三角形的**面积加权面法线**重算，并与基础法线点积做符号保护；
- 法线统计覆盖**所有 submesh** 的三角形（`Bake(..., triangleFilter: null)`）。

---

## 4. 产物与效果

| 项 | 数值 |
| :--- | :--- |
| 形态键 | +2 |
| 顶点数 | 未开细分 +0；开 1 阶 ×4、2 阶 ×16、3 阶 ×64（**仅遮罩区**） |
| 材质 / 渲染器 / 骨骼 | +0 / +0 / +0 |
| 构建日志 | `共形细分完成：层数 2/2，顶点 15234 → 18901，三角形 … （红 N / 绿缝合 M）` |

---

## 5. 能力边界

| # | 限制 | 原因 | 绕过 |
| :-- | :--- | :--- | :--- |
| B1 | 默认不细分 | 细分会让构建时间与顶点数上升（且老 Avatar 形态键很多） | 需要更好轮廓时把 `buildTimeSubdivLevels` 设 1~2 |
| B2 | 形态键 > 60 自动跳过细分 | 内存/时间保护 | 无法绕过；位移仍正确 |
| B3 | 幅度不随 Plug 粗细变化 | 烘焙时 `plugRadius` 固定为 `referencePlugRadius` | 需要自适应请用路径 A；或把 `referencePlugRadius` 设成常见粗细 |
| B4 | 不随速度变化 | 烘焙时 `SignedVelocity = 0`；`velocitySmoothing`/`pushInStrength`/`velocityPullBoost`/`enableVelocityFriction` 不参与 | 路径 A |
| B5 | 遮罩是 UV 空间的 | 采样 `mesh.uv` | 让目标部位独占 UV 岛 |
| B6 | 无 UV0 → 全部同权重 | 插值用 UV0 分类 | 确保有 UV0（校验器会拦） |
| B7 | 法线增量覆盖所有 submesh | `triangleFilter = null` | 让目标部位单独一个 submesh |
| B8 | 网格必须可读 | 需要 `vertices`/`triangles`/骨骼权重 | FBX 勾 Read/Write |
| B9 | 形变烘焙死 | 构建期算好 | 改参数后重新构建 |
| B10 | 开放曲面水密自检必然 false | 边界边本来就存在 | 只看「非流形边 = 0」与「越界索引 = 0」 |

---

## 6. 性能

| 项目 | 数值 |
| :--- | :--- |
| 构建期（不细分） | 4 帧 × 顶点数 次 `Evaluate` + 5 次全网格三角遍历，10 万顶点量级在秒级 |
| 构建期（1 阶细分） | 遮罩区三角形 ×4，形态键帧数 ×新增顶点；通常仍是秒级，但 60 帧以上的网格会被跳过 |
| 运行时 CPU | 0（没有 `Runtime/` 脚本） |
| 运行时 GPU | 形态键插值由引擎蒙皮阶段完成；顶点数增加会体现在 perf rank 的 Triangles 项 |

**建议**：先用默认（不细分）调参数，满意后再开 1 阶看轮廓是否明显变好；`2` 阶只在特写场景值得。
