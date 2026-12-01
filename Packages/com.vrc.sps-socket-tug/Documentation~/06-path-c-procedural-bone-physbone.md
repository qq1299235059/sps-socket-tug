# 06. 路径 C：程序化骨骼 + VRCPhysBone

> **状态：已实现（仅限用户显式选择）。**
> `PathCImplemented = true`；`PathC_ProceduralBoneBackend.Apply` 走完整流程，
> `ProceduralBoneRigBuilder` 生成骨骼链、剥离权重、配置 `VRCPhysBone`。
> **未完成**：四向 Contact 的「接近度 → 骨骼旋转」动画层（Receiver 与参数已生成，但没有消费者），
> 因此 `enableFourWayContactTilt` 默认 `false`。

---

## 1. 为什么需要显式选择

路径 C 不碰材质，但要**改骨骼与蒙皮权重**：多 4 个 Transform（其中 1 个参与蒙皮）+ 1 个
`VRCPhysBone`。这对 perf rank 是实打实的成本，而且手感（弹簧、惯性）与路径 B 的形态键完全不同。
所以 `Auto` **永远不会**选它——`SpsTugBackendRouter.Resolve` 只有「A → 否则 B」两个出口。

---

## 2. 执行流程（`Apply`）

```text
1. 克隆网格（Object.Instantiate）→ renderer.sharedMesh      ← 源 FBX 零改动
2. ProceduralBoneRigBuilder.Build(inst)
   ├─ 读 uv + 骨骼权重（GetBonesPerVertex / GetAllBoneWeights）
   ├─ 主导父骨骼投票                      （Pull > 0.2 的顶点的累计权重最高者）
   ├─ 建 Anchor → Driver → DeformPB → End 四级链（局部 +Z 对齐拔出土方向）
   ├─ 扩充 renderer.bones / mesh.bindposes
   └─ 按遮罩非线性剥离原权重到 DeformPB
3. ConfigurePhysBone（在 DeformPB 所在物体上）
4. 可选 CreateContactReceivers（四向，仅当 enableFourWayContactTilt）
5. Binding = { Kind = BoneTransform, DriverBone = Driver, BoneAxisSign = 1 }
6. PathCImplemented = true
```

日志会报告：父骨骼名、Anchor 名、新骨骼索引、剥离了多少顶点、PhysBone 三个参数、Contact 数量。

---

## 3. 骨骼链

```text
[dominantBone（如 Hips）]
 └── __SpsTug_Anchor_{id}          位于 Socket 入口，局部 +Z 对齐拔出方向
      └── __SpsTug_Driver_{id}     由 FX 状态机驱动 localPosition.z
           └── __SpsTug_DeformPB_{id}   挂 VRCPhysBone，写入 renderer.bones 承担蒙皮
                └── __SpsTug_DeformPB_End   localPosition = (0,0,0.035)，弹簧力臂
```

- **主导父骨骼投票**：遍历 `Pull > 0.2` 的顶点，按原 `BoneWeight` 累计权重选最高者；
  若投不出来（无蒙皮数据/无遮罩命中），回退到渲染器的 `rootBone` 或渲染器自身。
- **`DeformTipLength = 0.035f`**：End 骨骼位置，决定 PhysBone 的惯性力臂。
- **绑定矩阵**：`newBindposes[N] = deformPB.worldToLocalMatrix * renderer.transform.localToWorldMatrix`。
  注意代码里**刻意在骨骼摆位之后**才写 `mesh.bindposes`——因为 Unity 2022.3 的
  `GetAllBoneWeights()` / `GetBonesPerVertex()` 返回的 `NativeArray` 绑定在网格内部数据上，
  任何网格写入都会让句柄失效（代码注释里专门写明了这一点，并一次性拷出到托管数组）。

### 权重剥离公式

```text
w_tug = clamp01( pow(smoothstep01(pull), clamp(falloffPower * lerp(0.65, 2.2, stiffness), 0.05, 12)) )
若 w_tug <= 1e-4 → 原权重不动
否则：原各项权重 × (1 - w_tug)，再加入 (newBone, w_tug)，排序取前 4，归一化到 1
```

与变形数学完全同构——所以「洞口内圈集中、外圈平滑摊开」的手感和路径 B 一致。

---

## 4. `VRCPhysBone` 配置（SDK 3.10.6 真实 API）

| 字段 | 值 |
| :--- | :--- |
| `rootTransform` | `__SpsTug_DeformPB_{id}` |
| `integrationType` | `Advanced` |
| `pull` / `spring` / `stiffness` | `physBone.pull` / `.spring` / `.stiffness`（默认 0.72 / 0.82 / 0.20） |
| `immobileType` / `immobile` | `World` / `physBone.immobile`（默认 0.80） |
| `limitType` | `Angle` |
| `maxAngleX` / `maxAngleZ` | `physBone.maxTiltAngle`（默认 22°） |
| `allowGrabbing` | `VRCPhysBoneBase.AdvancedBool.False` + `grabFilter { allowSelf=false, allowOthers=false }` |
| `allowPosing` | `AdvancedBool.False` + `poseFilter` 同上 |
| `allowCollision` | `AdvancedBool.False` + `collisionFilter` 同上 |
| `grabMovement` | `0` |
| `parameter` | **空字符串** → 不占任何同步参数 |

> **注意 SDK 3.10.6 的 API 细节**：抓取/摆拍/碰撞权限是**双段式**——
> `allowGrabbing/allowPosing/allowCollision` 是 `AdvancedBool`，真正的过滤在
> `grabFilter/poseFilter/collisionFilter`（`PermissionFilter`）。只关其中一个是不够的，
> 代码两段都关。

### 崩开回弹怎么来的

`Latched` 期间 FX 曲线把 `Driver.localPosition.z` 推到 `maxPullDistance`；
一旦 `Depth > maxPullDistance`，状态机切到 `SnapBounce`（骨骼绑定的脱钩过渡时长 **0 秒**），
`Driver` 一帧内跳回原点，子骨骼 `DeformPB` 受 `spring = 0.82` 牵引高速弹回并越过原点内凹回震——
**完全物理驱动**，不需要任何过冲关键帧。

---

## 5. 四向 Contact 倾斜（已实现，默认关闭）

`enableFourWayContactTilt = true` 时会生成：

| 项 | 值 |
| :--- | :--- |
| 数量 | 4 个（Up / Down / Left / Right） |
| 位置 | `Anchor` 下 `方向 * (referencePlugRadius × 1.35) + (0,0,0.015)` |
| 组件 | `VRCContactReceiver`，`Sphere`，`radius = referencePlugRadius × 1.2` |
| 类型 | `Proximity` |
| `collisionTags` | `{ "Finger" }` |
| `localOnly` | `true`（零同步位开销，各客户端本地独立运算） |
| 参数 | `SPS_Tug_Prox{Up,Down,Left,Right}_{id}`，并注册进 FX 控制器 |

**倾斜层**（`TugAnimatorGenerator.BuildTiltLayers`）：路径 C 后端在生成满 4 个接收器后，会把 4 个参数名写进
`SpsTugAnimBinding`（`TiltUp/Down/Left/RightParam` + `TiltMaxAngle`），动画生成器据此追加两层：

| 层 | 混合参数（X / Y） | 写入属性 | 角点值 |
| :--- | :--- | :--- | :--- |
| `Tug/TiltPitch` | `ProxDown` / `ProxUp` | `Driver` 的 `m_LocalEulerAngles.x` | (0,0)=0，(1,0)=+max，(0,1)=−max，(1,1)=0 |
| `Tug/TiltYaw` | `ProxRight` / `ProxLeft` | `Driver` 的 `m_LocalEulerAngles.y` | 同上 |

之所以用 2D Freeform Cartesian 的 4 角而不是做「减法」：`(A − B)` 对 A、B 都是线性的，而 Cartesian 是双线性插值，
因此 4 个角点就能**精确**复现 `(A − B) × maxTiltAngle`，完全不需要在 Animator 里做算术。
没有插头靠近时 4 个 Proximity 都是 0 → 旋转为 0，所以这两层常驻也不会产生副作用。

**验证**：`Tools ▸ SPS Socket Tug ▸ Run Path C Bone Test`（`enableFourWayContactTilt = true`）会断言
`contactReceivers = 4`、控制器出现 `Tug/TiltPitch` 与 `Tug/TiltYaw`、4 个 `SPS_Tug_Prox*` 参数、
倾斜树为 2D Cartesian 且角点角度 = `maxTiltAngle`（CI 实测 `pitchMaxDeg=22.0`）。

---

## 6. 已知限制

| # | 限制 | 影响 | 绕法 |
| :-- | :--- | :--- | :--- |
| C1 | 四向倾斜默认关闭 | 打开会多 4 个本地 Contact + 2 个覆盖层（0 同步位，但有本地物理/动画开销） | 需要斜拔跟随时再打开；`maxTiltAngle` 控制幅度 |
| C2 | 需要网格有蒙皮权重 | 权重投不出来时日志显示「未剥离权重」，形变几乎没有 | 确认 Body 是正常蒙皮网格 |
| C3 | 多 4 个 Transform + 1 PhysBone | perf rank 的骨骼/PhysBone 项上升 | 只在关键 Socket 上用 |
| C4 | `maxTiltAngle` 复用为 `maxAngleX/Z` | 调大会让骨骼更容易偏摆（可能穿模） | 22° 附近最稳 |
| C5 | 与路径 B 二选一 | 同一个 Socket 不会同时产生形态键与骨骼 | 想要「骨骼弹 + 形态键收口」需手工混搭，当前未提供 |
| C6 | 不随 Plug 粗细/速度自适应 | 与路径 B 相同（材质参数不在路径 C 的载体上） | 路径 A |
| C7 | `DeformPB` 直接受 `Driver` 驱动，`PhysBone` 只在这一根上 | 没有多段骨骼链，极端拉伸可能显得"直" | 调 `spring` / `stiffness` |

---

## 7. 自检

菜单 `Tools ▸ SPS Socket Tug ▸ Run Path C Bone Test` 会验证：

- 骨骼链是否齐全（Anchor / Driver / DeformPB / End）；
- `renderer.bones` 与 `mesh.bindposes` 是否同步扩充；
- 权重是否真的剥离（剥离顶点数 > 0）；
- `VRCPhysBone` 是否挂上且关键字段符合预期（禁抓取/禁摆拍/禁碰撞）；
- 四向 Contact 在开启时是否生成 4 个且参数已注册。

构建日志（正常）：

```text
[SPS Socket Tug] 路径 C 已生成：父骨骼「Hips」→「__SpsTug_Anchor_01」
（新骨骼索引 37，权重剥离 214 个顶点，PhysBone 参数 pull=0.72 spring=0.82 stiffness=0.20，Contact 0 个）。
```
