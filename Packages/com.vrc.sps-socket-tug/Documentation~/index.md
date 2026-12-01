# SPS Socket Tug 设计手册

`com.vrc.sps-socket-tug` v0.9.0 —— VRChat Avatar 的 VRCFury SPS Socket「拔出粘连」形变工具。

本目录是**包内手册**，写给两类读者：

- **使用者**：想知道某个参数到底干什么、为什么没效果 → 先读 [01](01-component-and-mask-workflow.md)，
  再看 [05](05-path-b-buildtime-subdiv-blendshape.md) 或 [06](06-path-c-procedural-bone-physbone.md)。
- **二次开发者**：想接手 lilToon/Poiyomi 适配器或修改管线 → 按顺序读 00 → 02 → 03 → 04 → 05 → 06。

---

## 阅读顺序

| # | 文档 | 主题 | 0.9.0 状态 |
| :-- | :--- | :--- | :--- |
| 00 | [架构与路线图](00-architecture-and-roadmap.md) | 目录、类职责、数据流、Auto 路由、里程碑 | 三条后端 + lilToon 同源适配器已落地；Poiyomi 与 D1 未完成 |
| 01 | [组件、Inspector 与遮罩](01-component-and-mask-workflow.md) | 挂载方式、面板按钮、遮罩语义、烘焙器 | ✅ 全部可用 |
| 02 | [NDMF 与 VRCFury 管线](02-ndmf-vrcfury-pipeline.md) | 三阶段时序、参数注入、三态锁存、动画绑定 | ✅ 可用（注入源已修正为 Socket 自身物体） |
| 03 | [网格隔离与着色器一致性](03-mesh-isolation-and-shader-parity.md) | 原地 Submesh 切分、独立细分着色器、家族判定、lilToon 同源适配 | ✅ 切分 + 独立着色器 + **lilToon 同源细分**；⛔ Poiyomi |
| 04 | [路径 A：GPU 曲面细分](04-path-a-gpu-tessellation.md) | 切分 → 派生材质 → Hull/Domain（含 lilToon 同源注入） | ⚠️ 已实现，Auto 仅对 Unity 内置启用 |
| 05 | [路径 B：构建期共形细分](05-path-b-buildtime-subdiv-blendshape.md) | 红绿细分、形态键烘焙、预算与自检 | ✅ 可用（细分默认关） |
| 06 | [路径 C：程序化骨骼](06-path-c-procedural-bone-physbone.md) | 四级骨骼链、权重剥离、PhysBone、四向倾斜层 | ✅ 可用（倾斜默认关） |

---

## 一分钟架构速览

```text
 SpsSocketTugComponent (Runtime, IEditorOnly)   ← 自定义 Inspector / 预览 / 烘焙器在此挂载
        │
        │  NDMF Generating（Before MA）
        ├─► SpsTugValidator          中文校验（含 UV0 / Socket 类型 / 遮罩通道）
        ├─► SpsTugSocketResolver     反射读 VRCFuryHapticSocket → 原点 + 外法线 + 极性
        ├─► SpsTugMask.Load          Blit+ReadPixels → Pull/Pinch/Tess/Stiffness
        ├─► SpsTugBackendRouter      Auto：内置材质→A，其余→B（C 需显式选）
        ├─► TugAnimatorGenerator     空 FX 控制器 + 3 个 Float 参数
        └─► VrcFuryBridge            FullController + 3 条 Inject Parameters
        │
        │  NDMF Transforming（After MA，先重解算 Socket 几何）
        ├─► PathA 切分 submesh + 派生材质换 Shader + 写材质参数
        ├─► PathB 可选红绿共形细分 + 烘焙 2 个形态键
        ├─► PathC 四级骨骼链 + 权重剥离 + VRCPhysBone
        ├─► TugAnimatorGenerator.Build   写 Idle / Latched / SnapBounce 曲线
        └─► DestroyImmediate(Component)
        │
        │  NDMF Optimizing
        └─► SpsTugPipeline.Cleanup   兜底清理
```

参数链路：

```text
VRCFury SPS Socket 实时测量
  __sps_depth_local ────────► Tug_SPS_Depth ─────► 状态机条件 + 1D BlendTree 位置
  __sps_plug_radius_local ──► Tug_SPS_PlugRadius ─► 路径 A 材质属性（B/C 无消费者）
  __sps_velocity_local ─────► Tug_SPS_Velocity ──► 路径 A 材质属性（B/C 无消费者）
```

---

## 诚实声明

每篇文档顶部都有状态标签：

- **✅ 已实现**：有可运行代码，构建后能看到结果；
- **⚠️ 有条件/部分**：能用，但有明确前提或缺口（例如路径 A 只对 Unity 内置近似一致、
  路径 C 的四向倾斜层没写）；
- **⛔ 未实现**：只有接口/常量/序列化字段，或调用会被拒绝。

具体到 0.9.0，**尚未实现**的能力有：Poiyomi 细分适配器、模式 D1（`_VFGridFinal` 扫描）、
伴生渲染器（`CompanionChildRenderer`）、EMA 速度差分层。
（lilToon 同源细分、四向 Contact 倾斜层、`syncOutlinePass` / `syncShadowCasterPass`、
`velocitySmoothing` 均已在 0.9.0 落地。）

---

## 相关文档（包外）

| 文档 | 位置 |
| :--- | :--- |
| 5 分钟上手 | 工程根 `docs/QUICKSTART.md` |
| **测试指南（自检菜单逐条说明）** | 工程根 `docs/TESTING_GUIDE.md` |
| 验收清单（五项测试） | 工程根 `docs/QA_CHECKLIST.md` |
| 已知限制 | 工程根 `docs/KNOWN_LIMITATIONS.md` |
| 内部接口契约 | 工程根 `docs/INTERNAL_CONTRACT.md` |
