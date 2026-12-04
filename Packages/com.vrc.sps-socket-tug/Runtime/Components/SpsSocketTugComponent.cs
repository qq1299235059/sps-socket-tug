using System;
using System.Collections.Generic;
using UnityEngine;
#if VRC_SDK_VRCSDK3
using VRC.SDKBase;
#endif

namespace Vrc.SpsSocketTug
{
    /// <summary>
    /// 变形实现后端模式：允许用户在智能自动、形态键、GPU 硬件曲面细分、程序化动骨之间自由切换。
    /// </summary>
    public enum SpsTugBackendMode
    {
        [InspectorName("智能自动（推荐）")]
        Auto = 0,

        [InspectorName("GPU 硬件曲面细分（路径 A）")]
        GpuShaderTessellation = 1,

        [InspectorName("形态键（路径 B · 全着色器兼容）")]
        BuildTimeSubdivBlendShape = 2,

        [InspectorName("程序化动骨 + PhysBone（路径 C）")]
        ProceduralBonePhysBone = 3,

        [InspectorName("自动激进（优先 lilToon 同源细分）")]
        AutoAggressive = 4
    }

    /// <summary>
    /// 遮罩通道解析模式：兼顾新手单通道黑白图与进阶四通道精细控制。
    /// </summary>
    public enum SpsTugMaskChannelMode
    {
        [InspectorName("单通道灰度自动推导")]
        SingleChannelAutoDerive = 0,

        [InspectorName("四通道 RGBA（R牵引 / G收口 / B细分 / A刚度）")]
        FourChannelRGBA = 1
    }

    [Serializable]
    public class SpsTugGeometrySettings
    {
        [Tooltip("实质插入确认深度阈值（Local 单位，负值代表进入内部）。只有曾深入超过此值才会激活拔出粘连锁存，防止未插先吸。")]
        [Range(-0.15f, -0.005f)]
        public float latchEnterDepth = -0.030f;

        [Tooltip("拔出阶段开始产生向外牵引的起始深度（Local 单位）。略小于 0 可让尖端快到洞口时就提前带动内壁。")]
        [Range(-0.08f, 0.02f)]
        public float pullStartDepth = -0.015f;

        [Tooltip("皮肤最多可被拉出的最大拉伸长度（Local 单位）。当拔出到达下方「脱钩极限位置」时，变形恰好达到 100% 此长度。")]
        [Range(0.005f, 0.15f)]
        public float maxPullDistance = 0.045f;

        [Tooltip("红色极限环位置 / 崩开脱钩回弹深度（Local 单位，0 为入口，正值向外、负值向内）。拔出超过此位置时变形达到满值并立即弹回。")]
        [Range(-0.02f, 0.15f)]
        public float snapReleaseDepth = 0.045f;

        /// <summary>返回有效的脱钩弹回极限深度（确保严格大于起拉位置，防止零除或状态机死锁）。</summary>
        public float GetEffectiveReleaseDepth()
        {
            return Mathf.Max(pullStartDepth + 0.004f, snapReleaseDepth);
        }

        [Tooltip("漏斗纵切面非线性衰减幂次（越大越集中于洞口内圈呈深凹悬链线，越小越平缓带动大片皮肤）。")]
        [Range(0.4f, 4.0f)]
        public float falloffPower = 1.65f;

        [HideInInspector]
        [Range(0.0f, 1.0f)]
        public float rimPinchStrength = 0.0f;

        [Tooltip("是否根据当前交互 Plug 的粗细（Plug Radius）自适应缩放拉出幅度，避免极细物体触发过大外翻。")]
        public bool scaleByPlugRadius = true;

        [Tooltip("触发 100% 预设拉伸幅度所对应的参考标准 Plug 半径（Local 单位）。")]
        [Range(0.005f, 0.08f)]
        public float referencePlugRadius = 0.025f;

        [Tooltip("洞口唇缘的静止基准半径（Local 单位）。仅用于单通道遮罩自动推导唇缘收束圈与预览显示。")]
        [Range(0.002f, 0.06f)]
        public float entryRadius = 0.012f;

        [Tooltip("自动根据遮罩区顶点平均表面法线判断拔出方向的正负号（推荐开启，可自适应任何 Socket 朝向约定）。")]
        public bool autoDetectAxisPolarity = true;

        [Tooltip("当自动判断方向失效或需要反向时手动翻转拔出方向。")]
        public bool invertOutwardAxis = false;

        [Tooltip("启用手动局部原点与拔出方向覆盖（默认关闭，自动取 Target SPS Socket 的 Transform 位置与外法线轴）。")]
        public bool overrideSocketAxis = false;

        public Vector3 localOriginOffset = Vector3.zero;
        public Vector3 localOutwardAxis = Vector3.forward;
    }

    [Serializable]
    public class SpsTugDynamicsSettings
    {
        [Tooltip("启用内部往返运动时的有符号速度（Velocity）动摩擦跟随（推入微陷、拔出微带）。")]
        public bool enableVelocityFriction = true;

        [Tooltip("向内推入时的摩擦内陷幅度系数。")]
        [Range(0.0f, 1.0f)]
        public float pushInStrength = 0.35f;

        [Tooltip("向外快速抽拔时的速度附加牵引增益（Local 单位）。")]
        [Range(0.0f, 0.06f)]
        public float velocityPullBoost = 0.015f;

        [Tooltip("注入速度参数的平滑时长（秒）。值越大越顺滑、响应越迟钝；实现方式是交给 VRCFury 的参数平滑（FullController.smoothedPrms），不会增加动画层。")]
        [Range(0.02f, 0.5f)]
        public float velocitySmoothing = 0.15f;

        [Tooltip("超过最大拉伸阈值崩开时的回弹持续时间（秒）。")]
        [Range(0.03f, 0.40f)]
        public float snapBackDuration = 0.12f;

        [Tooltip("脱离回弹时的软肉过冲回震比例（0 = 无过冲平滑归零，0.35 = 弹回后向内轻微果冻回震再平息）。")]
        [Range(0.0f, 0.8f)]
        public float snapOvershootBounce = 0.35f;

        [Header("内部抽拔强粘连（插入深处往外拔即拉扯并保持）")]
        [Tooltip("开启后，插入深处（如 80% 深度）只要往外拔即会平滑带出皮肤并持续保持（中途停顿也不松开），直到往里推回或完全拔出弹回。")]
        public bool enableInternalDrag = true;

        [Tooltip("内部抽拔时保持的拉扯幅度比例（10%~100%；到达出口起拉位置后会平滑衔接到 100% 满拉）。")]
        [Range(0.1f, 1.0f)]
        public float internalDragStrength = 0.75f;

        [Tooltip("触发内部拉扯所需的外拔速度阈值（m/s，越小越灵敏；推回解除阈值自动取其 75%）。")]
        [Range(0.005f, 0.20f)]
        public float internalDragTriggerVelocity = 0.02f;

        [Tooltip("内部拉扯进入与推回收回的过渡时长（秒）。")]
        [Range(0.02f, 0.40f)]
        public float internalDragBlendDuration = 0.12f;

        // [v2.0.0 Audit] v1.3.0 临时引入，v1.3.2 已回退为统一使用 internalDragBlendDuration；仅保留序列化兼容。
        [HideInInspector]
        public float internalDragReleaseDuration = 0.35f;
    }

    [Serializable]
    public class SpsTugTessellationSettings
    {
        [Tooltip("路径 A：GPU 硬件曲面细分最大倍率（仅在激活拉伸且处于遮罩内时动态生效，平时恒为 1 倍零开销）。")]
        [Range(1.0f, 24.0f)]
        public float maxTessellationFactor = 12.0f;

        [Tooltip("Phong 曲面平滑强度，用于在拉伸前消除原始低模的多边形硬棱。")]
        [Range(0.0f, 1.0f)]
        public float phongSmoothing = 0.35f;

        [Tooltip("路径 B：NDMF 构建期 C# 局部网格预细分迭代阶数（0 = 关闭；1 阶 = 1拆4，2 阶 = 1拆16）。网格已有大量形态键（>60 个）时会自动跳过细分以避免构建时间与内存暴涨。")]
        [Range(0, 3)]
        public int buildTimeSubdivLevels = 0;

        [Tooltip("当目标网格包含多个 Submesh（如身体+脸+衣服合并网格）时，自动根据 UV 遮罩非零像素检测所属 Submesh；关闭则使用下方手动索引。")]
        public bool autoDetectSubmeshIndex = true;

        [Min(0)]
        public int manualSubmeshIndex = 0;

        [Tooltip("若原材质启用了描边（lilToon Outline / Poiyomi Outline），同步对描边 Pass 注入相同的拉伸变形，防止描边脱节。")]
        public bool syncOutlinePass = true;

        [Tooltip("同步对 ShadowCaster 阴影投射 Pass 注入相同的拉伸变形，确保近景自阴影吻合。")]
        public bool syncShadowCasterPass = true;

        [HideInInspector]
        public Mesh preSubdividedOriginalMesh;

        [HideInInspector]
        public Mesh preSubdividedMeshAsset;
    }

    [Serializable]
    public class SpsTugPhysBoneSettings
    {
        [Range(0.1f, 1.0f)]
        public float pull = 0.72f;

        [Range(0.1f, 1.0f)]
        public float spring = 0.82f;

        [Range(0.0f, 1.0f)]
        public float stiffness = 0.20f;

        [Tooltip("高数值 World Immobile 可屏蔽角色跑跳引发的无故晃动，仅对拔出瞬断回弹产生果冻震颤。")]
        [Range(0.0f, 1.0f)]
        public float immobile = 0.80f;

        [Tooltip("是否在 Socket 出口外圈自动生成上/下/左/右 4 个微距 Contact Receiver，并生成「接近度 → Driver 骨骼倾斜」动画层。\n" +
                 "开启后斜向拔出时漏斗会朝插头离开的一侧倾斜（默认关闭，避免额外的 4 个本地 Contact 开销）。")]
        public bool enableFourWayContactTilt = false;

        [Range(0.0f, 45.0f)]
        public float maxTiltAngle = 22.0f;
    }

    /// <summary>额外形态键条目：tug 期间自动驱动到指定权重（用于嘴唇形状修正等）。</summary>
    [Serializable]
    public class SpsTugExtraBlendShape
    {
        [Tooltip("留空则使用组件的 Target Mesh。")]
        public SkinnedMeshRenderer renderer;

        [Tooltip("形态键名称（必须与目标网格上的名字完全一致）。")]
        public string blendShapeName = "";

        [Tooltip("tug 激活期间的目标权重（0~100）。")]
        [Range(0f, 100f)]
        public float targetWeight = 100f;

        [Tooltip("拉出/回弹时是否也保持该权重（关闭则只在拉扯期间生效）。")]
        public bool holdDuringSnapBack = false;

        [Tooltip("开启：按下方「触发阈值 → 满值距离」随拉出距离平滑渐变到目标权重；关闭：进入拉扯态即推到目标权重。")]
        public bool scaleWithPull = true;

        [Tooltip("开始产生形变的拉出距离阈值（相对起拉点，Local 单位/米，例如 0.010 = 拉出 10mm 时开始触发）。")]
        [Min(0f)]
        public float triggerPullDistance = 0.000f;

        [Tooltip("达到目标最大权重时的拉出距离（相对起拉点，Local 单位/米，例如 0.020 = 拉出 20mm 时达到 100% 目标权重）。")]
        [Min(0f)]
        public float fullPullDistance = 0.030f;
    }

    /// <summary>
    /// 游戏内控制、Plug 粗细适配与联动形态键设置。
    /// · SystemToggle：游戏内总开关（1 bit Bool），关闭后整套拉扯与形态键立即归零停用；
    /// · PlugFit Wheel：游戏内 0~100% 轮盘，实时适配 Plug 粗细（驱动口径形态键 + 缩放拉扯幅度/半径）；
    /// · PreTug：可选仅在插入/拔出时自动张开口径形态键；
    /// · Extra：拉扯期间按触发区间自动驱动一组塑形/收口形态键。
    /// </summary>
    [Serializable]
    public class SpsTugBlendShapeSettings
    {
        [Header("游戏内总开关")]
        [Tooltip("是否在 VRChat 表达式菜单中生成「拉扯开关」（占用 1 bit 同步参数），关闭后整套拉扯与联动形态键立即归零。")]
        public bool enableSystemToggle = true;

        [Tooltip("总开关参数名（Bool，占用 1 bit）。")]
        public string systemToggleParameter = "SPS_Tug_Enable";

        [Tooltip("进入世界时拉扯系统是否默认开启。")]
        public bool systemToggleDefaultOn = true;

        [Header("菜单安装设置（无缝兼容 Modular Avatar）")]
        [Tooltip("多项菜单同时启用时的子菜单名称；留空则直接平铺进目标菜单（或父级 MA Menu Group）。")]
        public string menuFolderName = "SPS 牵引";

        [Tooltip("可选：指定安装到的目标 VRCExpressionsMenu 资产（与 MA Menu Installer 的 Install Target 一致；留空则自动挂入父级 MA 菜单或 Avatar 根菜单）。")]
        public ScriptableObject menuInstallTarget;

        [Header("游戏内半径调节轮盘（纯单形态键绑定）")]
        [Tooltip("生成一个 0~100% 轮盘菜单，单纯将下方选中的单个形态键绑定到轮盘（0% = 0 权重，100% = 满格权重），不干涉任何拉扯逻辑。")]
        public bool enableWrapWheel = false;

        [Tooltip("绑定到轮盘的形态键名称（例如张开半径 / 口径形态键）。")]
        public string preTugBlendShapeName = "";

        [Tooltip("轮盘参数名（Float，占用 8 bits）。")]
        public string wrapWheelParameter = "SPS_Tug_PlugFit";

        [Tooltip("进入世界时轮盘的默认刻度（0% ~ 100%）。")]
        [Range(0f, 1f)]
        public float wrapWheelDefaultValue = 0.5f;

        [Tooltip("轮盘调到 100% 时该形态键达到的最大权重（0~100）。")]
        [Range(0f, 100f)]
        public float wrapWheelMaxWeight = 100f;

        [Header("游戏内手动摆拍拉扯轮盘 + 一键复位")]
        [Tooltip("生成 0~100% 手动拉扯轮盘与「拉扯复位」按钮，用于摆 Pose 拍照；轮盘 > 0 时屏蔽 SPS 自动触发，归零后立即恢复 SPS 触发。")]
        public bool enableManualPullWheel = false;

        [Tooltip("手动摆拍拉扯轮盘参数名（Float，占用 8 bits）。")]
        public string manualPullWheelParameter = "SPS_Tug_ManualPull";

        [Tooltip("复位按钮的本地参数名（Bool，Local-Only 占 0 bit 同步内存）；留空则自动使用「轮盘参数名 + _Reset」。")]
        public string manualPullResetParameter = "";

        public string GetManualPullResetParameter()
        {
            if (!string.IsNullOrWhiteSpace(manualPullResetParameter)) return manualPullResetParameter.Trim();
            var baseName = string.IsNullOrWhiteSpace(manualPullWheelParameter) ? "SPS_Tug_ManualPull" : manualPullWheelParameter.Trim();
            return baseName + "_Reset";
        }

        // [v2.0.0 Audit] 以下 6 个字段在 v1.1.1 重构后已弃用，运行时/Animator 不再读取。
        // 为保持 v1.x 场景/预制件序列化与旧版 .spstug 预设文件兼容暂予保留，计划于 v2.0.0 统一移除。
        [HideInInspector] public bool enablePreTugBlendShape = false;
        [HideInInspector] public float preTugTargetWeight = 100f;
        [HideInInspector] public float preTugLeadDepth = -0.020f;
        [HideInInspector] public float preTugBlendDuration = 0.12f;
        [HideInInspector] public bool plugFitScalePull = false;
        [HideInInspector] public float plugFitMinPullScale = 0.35f;

        [Header("跟随拉扯的形态键")]
        public List<SpsTugExtraBlendShape> extraBlendShapes = new List<SpsTugExtraBlendShape>();
    }

    /// <summary>
    /// 用户挂载的核心非破坏性配置组件。
    /// 实现 IEditorOnly 接口：在 NDMF + VRCFury 构建期执行转换并自动销毁，绝不残留运行时非白名单脚本。
    /// </summary>
    [AddComponentMenu("SPS Socket Tug/SPS Socket Tug")]
    [DisallowMultipleComponent]
    public class SpsSocketTugComponent : MonoBehaviour
#if VRC_SDK_VRCSDK3
        , IEditorOnly
#endif
    {
        // =====================================================================
        // 1. 基础必填三要素（新手 30 秒极简配置区）
        // =====================================================================

        [Header("基础配置 (Basic Setup - 必填三项)")]
        [Tooltip("指定对应的 VRCFury SPS Socket 所在物体（若本组件直接挂在 SPS Socket 物体上可自动识别）。")]
        public GameObject targetSpsSocket;

        [Tooltip("指定需要产生拉扯变形的目标蒙皮网格（通常为 Body）。")]
        public SkinnedMeshRenderer targetMesh;

        [Tooltip("指定控制哪些面参与拉伸的 UV 权重遮罩贴图（支持普通黑白灰度图或进阶 RGBA 四通道贴图）。")]
        public Texture2D stretchMask;

        // =====================================================================
        // 2. 高级微调选项（折叠面板区，全部具备开箱即用默认值）
        // =====================================================================

        [Header("渲染后端与遮罩通道")]
        public SpsTugBackendMode backendMode = SpsTugBackendMode.Auto;
        public SpsTugMaskChannelMode maskChannelMode = SpsTugMaskChannelMode.SingleChannelAutoDerive;

        [Header("几何拉伸与唇缘包裹微调 (Pull Geometry & Rim Pinch)")]
        public SpsTugGeometrySettings geometry = new SpsTugGeometrySettings();

        [Header("动力学、摩擦与回弹手感 (Dynamics & Snap-Back)")]
        public SpsTugDynamicsSettings dynamics = new SpsTugDynamicsSettings();

        [Header("细分精度与材质 Pass 同步 (Tessellation & Submesh)")]
        public SpsTugTessellationSettings tessellation = new SpsTugTessellationSettings();

        [Header("包裹与修正形态键 (Wrap & Correction BlendShapes)")]
        public SpsTugBlendShapeSettings blendShapes = new SpsTugBlendShapeSettings();

        [Header("路径 C 专属：动骨物理与斜向偏角 (PhysBone & Tilt)")]
        public SpsTugPhysBoneSettings physBone = new SpsTugPhysBoneSettings();

        private void Reset()
        {
            // 若用户直接将组件挂在含有 SPS Socket 的节点或 Avatar 子节点上，尝试智能填充引用
            if (targetSpsSocket == null)
            {
                targetSpsSocket = gameObject;
            }

            if (targetMesh == null)
            {
                var root = transform.root;
                if (root != null)
                {
                    var bodyTr = root.Find("Body");
                    if (bodyTr != null)
                    {
                        targetMesh = bodyTr.GetComponent<SkinnedMeshRenderer>();
                    }
                }
            }
        }

        /// <summary>该配置是否已经在基础三要素层面完整（供 Inspector 横幅与验证器共用）。</summary>
        public bool HasRequiredFields =>
            targetSpsSocket != null && targetMesh != null && stretchMask != null;
    }
}
