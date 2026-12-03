using System;
using UnityEngine;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.Backends.PathC
{
    /// <summary>
    /// 路径 C：程序化父子双骨骼 + VRCPhysBone 弹簧过冲回弹。
    ///
    /// 构建流程（全部在 NDMF Transforming 阶段、只作用于克隆网格与新建物体）：
    ///  1. 克隆目标网格并写回 renderer.sharedMesh（非破坏性）；
    ///  2. 主导父骨骼投票（遮罩内顶点的累计权重最高者）；
    ///  3. Anchor → Driver → DeformPB → DeformPB_End 四级骨骼链，
    ///     局部 +Z 严格对齐 Socket 拔出方向；
    ///  4. 扩充 renderer.bones / bindposes，并把原始蒙皮权重按遮罩非线性剥离给新骨骼；
    ///  5. 在 DeformPB 上配置 VRCPhysBone（弹簧 + 角度限制 + 禁用抓取/摆拍）；
    ///  6. 可选的四向 Local-Only VRCContactReceiver 阵列；
    ///  7. 填写 <see cref="SpsTugAnimBinding"/>，让 FX 状态机驱动 Driver 的 localPosition.z。
    /// </summary>
    internal sealed class PathC_ProceduralBoneBackend : ISpsTugBackend
    {
        private const string LogPrefix = "[SPS Socket Tug]";

        /// <summary>
        /// 路径 C 是否已经完成实现（关闭时 Auto 永远不会选中它）。
        /// 本版本骨骼装配、权重剥离、PhysBone 与 Contact 已全部打通，因此默认可用；
        /// <see cref="Apply"/> 在完整成功后会再次置位，保证未来若需要降级时路由仍然可信。
        /// </summary>
        public static bool PathCImplemented { get; set; } = true;

        public SpsTugBackendMode Mode => SpsTugBackendMode.ProceduralBonePhysBone;

        public string DisplayName => "Procedural Bone + VRCPhysBone (原生果冻回弹)";

        public bool CanApply(SpsTugInstance inst, out string reason)
        {
            reason = null;

            if (!PathCImplemented)
            {
                reason = "路径 C 尚未在当前版本启用（程序化骨骼构建器未就绪）";
                return false;
            }

            if (inst == null)
            {
                reason = "路径 C：构建上下文为空";
                return false;
            }

            if (inst.Renderer == null || inst.Renderer.sharedMesh == null)
            {
                reason = "缺少目标 SkinnedMeshRenderer 或网格";
                return false;
            }

            if (inst.Socket == null)
            {
                reason = "路径 C：尚未解析出 SPS Socket 的原点与拔出方向";
                return false;
            }

            if (inst.Mask == null)
            {
                reason = "路径 C：缺少 UV 遮罩，无法计算蒙皮权重剥离";
                return false;
            }

            return true;
        }

        public void Apply(SpsTugInstance inst, nadena.dev.ndmf.BuildContext ctx)
        {
            if (inst == null) throw new ArgumentNullException(nameof(inst));

            if (!CanApply(inst, out var reason))
            {
                throw new InvalidOperationException($"路径 C 无法应用：{reason}");
            }

            var renderer = inst.Renderer;
            var source = renderer.sharedMesh;

            // ---- 1. 克隆网格（非破坏性：绝不写回用户 FBX）----
            var mesh = SpsTugMeshUtil.Clone(source, "_SpsTug_PathC_" + inst.Id);
            if (mesh == null)
            {
                throw new InvalidOperationException($"路径 C：网格「{source.name}」克隆失败。");
            }

            mesh.name = source.name + "_SpsTug_PathC_" + inst.Id;
            renderer.sharedMesh = mesh;
            inst.Mesh = mesh;

            // ---- 2~6. 骨骼链 / 绑定矩阵 / 权重剥离 / PhysBone / Contact ----
            var rig = ProceduralBoneRigBuilder.Build(inst);

            // ---- 7. 动画绑定：只驱动 Driver 的 localPosition.z ----
            var geo = inst.Geometry;
            inst.Binding = new SpsTugAnimBinding
            {
                Kind = SpsTugTargetKind.BoneTransform,
                Renderer = renderer,
                DriverBone = rig.Driver,
                BoneAxisSign = 1f,
                MaxPullDistance = geo.maxPullDistance,
                ReleaseDepth = geo.GetEffectiveReleaseDepth(),
                PullStartDepth = geo.pullStartDepth,
                LatchEnterDepth = geo.latchEnterDepth,
                SnapBackDuration = inst.Dynamics.snapBackDuration,
                SnapOvershoot = inst.Dynamics.snapOvershootBounce
            };

            // 四向 Contact：只有真正生成了 4 个 Proximity 接收器时，才让动画生成器补「倾斜层」。
            if (rig.ContactReceiverCount >= 4)
            {
                inst.Binding.TiltEnabled = true;
                inst.Binding.TiltMaxAngle = inst.PhysBoneSettings.maxTiltAngle;
                inst.Binding.TiltUpParam = "SPS_Tug_ProxUp_" + inst.Id;
                inst.Binding.TiltDownParam = "SPS_Tug_ProxDown_" + inst.Id;
                inst.Binding.TiltLeftParam = "SPS_Tug_ProxLeft_" + inst.Id;
                inst.Binding.TiltRightParam = "SPS_Tug_ProxRight_" + inst.Id;
            }

            inst.Applied = true;
            PathCImplemented = true;

            var parentName = rig.ParentBone != null ? rig.ParentBone.name : "(无)";
            var weightInfo = rig.WeightsTransferred
                ? $"权重剥离 {rig.WeightedVertexCount} 个顶点"
                : "未剥离权重（无可用蒙皮数据）";
            Debug.Log($"{LogPrefix} 路径 C 已生成：父骨骼「{parentName}」→「{rig.Anchor.name}」" +
                      $"（新骨骼索引 {rig.DeformBoneIndex}，{weightInfo}，" +
                      $"PhysBone 参数 pull={inst.PhysBoneSettings.pull:F2} spring={inst.PhysBoneSettings.spring:F2} " +
                      $"stiffness={inst.PhysBoneSettings.stiffness:F2}，Contact {rig.ContactReceiverCount} 个）。");
        }
    }
}
