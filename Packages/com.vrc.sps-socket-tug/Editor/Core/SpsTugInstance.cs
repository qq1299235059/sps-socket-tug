using System;
using System.Collections.Generic;
using UnityEngine;
using Vrc.SpsSocketTug;

namespace Vrc.SpsSocketTug.Editor.Core
{
    /// <summary>动画最终写到什么载体上（由各 Backend 在 Transforming 阶段决定）。</summary>
    internal enum SpsTugTargetKind
    {
        /// <summary>路径 A：写入派生材质球的下列 Float 属性。</summary>
        MaterialProperties = 0,

        /// <summary>路径 B：写入多帧 BlendShape 权重（0~100）。</summary>
        BlendShape = 1,

        /// <summary>路径 C：写入程序化 Driver 骨骼的 localPosition.z。</summary>
        BoneTransform = 2
    }

    /// <summary>
    /// 动画绑定描述：Animator 生成器只关心「写哪些曲线、写到哪、阈值是多少」，
    /// 完全不需要知道背后是 GPU 细分、形态键还是动骨。
    /// </summary>
    internal sealed class SpsTugAnimBinding
    {
        public SpsTugTargetKind Kind = SpsTugTargetKind.BlendShape;

        /// <summary>材质属性 / 形态键曲线所指向的渲染器。</summary>
        public Renderer Renderer;

        /// <summary>渲染器相对 Avatar 根节点的层级路径（Animator 曲线用）。</summary>
        public string RendererPath;

        /// <summary>路径 B：单个多帧形态键名称。</summary>
        public string BlendShapeName = SpsTugConstants.BlendShapePull;

        /// <summary>路径 B：回弹过冲用的内陷形态键名称。</summary>
        public string BlendShapePushInName = SpsTugConstants.BlendShapePushIn;

        /// <summary>路径 C：驱动骨骼。</summary>
        public Transform DriverBone;

        public string DriverBonePath;

        /// <summary>路径 C：轴向符号（localPosition 沿哪个方向为正）。</summary>
        public float BoneAxisSign = 1f;

        public float MaxPullDistance = 0.045f;
        public float ReleaseDepth = 0.045f;
        public float PullStartDepth = -0.015f;
        public float LatchEnterDepth = -0.03f;
        public float SnapBackDuration = 0.12f;
        public float SnapOvershoot = 0.35f;
        public bool VelocityEnabled = true;
        public bool RadiusEnabled = true;

        /// <summary>有效的脱钩弹回深度（确保严格大于起拉位置）。</summary>
        public float EffectiveReleaseDepth => Mathf.Max(PullStartDepth + 0.004f, ReleaseDepth);

        /// <summary>路径 A 材质属性名（与 SpsSocketTugCore.hlsl 严格一致）。</summary>
        public static readonly string[] MaterialPropertyNames =
        {
            SpsTugConstants.PropPullLatch,
            SpsTugConstants.PropDepth,
            SpsTugConstants.PropPlugRadius,
            SpsTugConstants.PropSignedVelocity
        };

        // ---- 路径 C 可选的「四向 Contact → 骨骼倾斜」通道 ----
        /// <summary>是否生成倾斜层（由路径 C 后端在生成了 4 个 Proximity 接收器后置 true）。</summary>
        public bool TiltEnabled;

        /// <summary>最大倾斜角度（度）。</summary>
        public float TiltMaxAngle = 22f;

        public string TiltUpParam;
        public string TiltDownParam;
        public string TiltLeftParam;
        public string TiltRightParam;

        // ---- 包裹 / 修正形态键 ----
        public Renderer PreTugRenderer;
        public string PreTugBlendShapeName;
        public float PreTugTargetWeight = 100f;
        public float PreTugLeadDepth = -0.02f;
        public List<TugExtraBlendShapeBinding> ExtraBlendShapes = new List<TugExtraBlendShapeBinding>();
        public string WrapWheelParam;
        public float WrapWheelMaxWeight = 100f;
    }

    internal sealed class TugExtraBlendShapeBinding
    {
        public Renderer Renderer;
        public string BlendShapeName;
        public float TargetWeight = 100f;
        public bool HoldDuringSnapBack;
    }

    internal static class SpsTugConstants
    {
        // ---- Animator 参数（VRCFury FullController 会自动重命名隔离多实例冲突）----
        public const string ParamDepth = "Tug_SPS_Depth";
        public const string ParamPlugRadius = "Tug_SPS_PlugRadius";
        public const string ParamVelocity = "Tug_SPS_Velocity";

        // ---- 材质属性（GPU 细分路径）----
        public const string PropPullLatch = "_SPSPullLatch";
        public const string PropDepth = "_SPSDepth";
        public const string PropPlugRadius = "_SPSPlugRadius";
        public const string PropSignedVelocity = "_SPSSignedVel";

        // ---- 生成物命名 ----
        public const string BlendShapePull = "SPS_Tug_Auto_Pull";
        public const string BlendShapePushIn = "SPS_Tug_Auto_PushIn";
        public const string BoneAnchorPrefix = "__SpsTug_Anchor_";
        public const string BoneDriverPrefix = "__SpsTug_Driver_";
        public const string BoneDeformPrefix = "__SpsTug_DeformPB_";
        public const string BridgeNamePrefix = "__SpsTug_VF Bridge_";
        public const string GeneratedFolder = "Assets/Generated/SpsSocketTugCache";
        public const string LegacyGeneratedFolder = "Assets/SpsSocketTug_GeneratedCache";
    }

    /// <summary>
    /// 单个 SpsSocketTugComponent 在构建期解析出的完整上下文。
    /// Generating 阶段填入引用与几何，Transforming 阶段被 Backend 填充具体生成物。
    /// </summary>
    internal sealed class SpsTugInstance
    {
        public string Id;
        public SpsSocketTugComponent Component;
        public GameObject AvatarRoot;

        // ---- Generating 阶段解析结果 ----
        public SpsTugSocketInfo Socket;
        public SkinnedMeshRenderer Renderer;
        public Mesh Mesh;
        public SpsTugMask Mask;
        public int SubmeshIndex;
        public SpsTugBackendMode ResolvedBackend;
        public AnimatorControllerHolder Controller;
        public GameObject Bridge;

        // ---- Transforming 阶段由 Backend 填充 ----
        public SpsTugAnimBinding Binding;

        /// <summary>组件上的「包裹 / 修正形态键」设置（构建期从组件拷入，组件销毁后仍然有效）。</summary>
        public Vrc.SpsSocketTug.SpsTugBlendShapeSettings BlendShapeSettings;
        public bool Applied;

        public SpsTugGeometrySettings Geometry => Component != null ? Component.geometry : new SpsTugGeometrySettings();
        public SpsTugDynamicsSettings Dynamics => Component != null ? Component.dynamics : new SpsTugDynamicsSettings();
        public SpsTugTessellationSettings Tessellation => Component != null ? Component.tessellation : new SpsTugTessellationSettings();
        public SpsTugPhysBoneSettings PhysBoneSettings => Component != null ? Component.physBone : new SpsTugPhysBoneSettings();

        public float WorldScale => Socket != null && Socket.WorldScale > 1e-6f ? Socket.WorldScale : 1f;
    }

    /// <summary>包一层，避免在实例里直接持有 UnityEditor.Animations 类型（保持 Core 层可读性）。</summary>
    internal sealed class AnimatorControllerHolder
    {
        public UnityEditor.Animations.AnimatorController Controller;
        public string Name;
    }
}
