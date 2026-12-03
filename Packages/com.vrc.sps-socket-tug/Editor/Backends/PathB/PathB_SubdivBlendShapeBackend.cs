using System;
using UnityEngine;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.Backends.PathB
{
    /// <summary>
    /// 路径 B：NDMF 构建期局部无裂缝预细分 + 多阶程序化形态键。
    /// 完全不修改材质与 Shader，因此对任何第三方 / 加密 / 冷门着色器 100% 兼容。
    /// </summary>
    internal sealed class PathB_SubdivBlendShapeBackend : ISpsTugBackend
    {
        public SpsTugBackendMode Mode => SpsTugBackendMode.BuildTimeSubdivBlendShape;

        public string DisplayName => "Build-Time Subdivision + Procedural BlendShapes (零材质侵入)";

        public bool CanApply(SpsTugInstance inst, out string reason)
        {
            reason = null;
            if (inst?.Renderer == null || inst.Renderer.sharedMesh == null)
            {
                reason = "缺少目标 SkinnedMeshRenderer 或网格";
                return false;
            }

            if (!SpsTugMeshUtil.IsReadable(inst.Renderer.sharedMesh))
            {
                reason = "目标网格未勾选 Read/Write Enabled，构建期无法读取顶点";
                return false;
            }

            return true;
        }

        public void Apply(SpsTugInstance inst, nadena.dev.ndmf.BuildContext ctx)
        {
            var renderer = inst.Renderer;
            var source = renderer.sharedMesh;

            var mesh = SpsTugMeshUtil.Clone(source, $"_SpsTug_{inst.Id}");

            var alreadyPreSubdivided = inst.Tessellation.preSubdividedMeshAsset != null && source == inst.Tessellation.preSubdividedMeshAsset;
            var levels = alreadyPreSubdivided ? 0 : Mathf.Clamp(inst.Tessellation.buildTimeSubdivLevels, 0, 3);
            if (levels > 0)
            {
                var shapeCount = mesh.blendShapeCount;
                if (shapeCount > 60)
                {
                    Debug.LogWarning(
                        $"[SPS Socket Tug] 网格「{source.name}」含 {shapeCount} 个形态键，构建期自动跳过 CPU 细分以防上传耗时过长。" +
                        "如需高精度细分，请在 Inspector「变形模式」中点击「提前生成细分网格」预先烘焙并保存网格资产。");
                }
                else
                {
                    var subFilter = mesh.subMeshCount > 1 ? Mathf.Clamp(inst.SubmeshIndex, 0, mesh.subMeshCount - 1) : -1;
                    mesh = ConformalMeshSubdivider.Subdivide(mesh, inst.Mask, levels, subFilter);
                }
            }

            var pullShape = SpsTugConstants.BlendShapePull + "_" + inst.Id;
            var pushShape = SpsTugConstants.BlendShapePushIn + "_" + inst.Id;

            // 只对「用户选定 / 自动识别」的那个材质槽（Submesh）烘焙，
            // 这样同 UV 空间里的另一个材质槽不会被一起带动。
            int[] submeshTriangles = null;
            var submesh = Mathf.Clamp(inst.SubmeshIndex, 0, Mathf.Max(0, mesh.subMeshCount - 1));
            if (mesh.subMeshCount > 1)
            {
                var triangles = mesh.GetTriangles(submesh);
                if (triangles != null && triangles.Length >= 3)
                {
                    submeshTriangles = triangles;
                }
            }

            ProceduralBlendShapeBaker.Bake(mesh, inst, submeshTriangles, pullShape, pushShape);

            mesh.name = source.name + "_SpsTug_" + inst.Id;
            renderer.sharedMesh = mesh;
            inst.Mesh = mesh;

            var geo = inst.Geometry;
            inst.Binding = new SpsTugAnimBinding
            {
                Kind = SpsTugTargetKind.BlendShape,
                Renderer = renderer,
                BlendShapeName = pullShape,
                BlendShapePushInName = pushShape,
                MaxPullDistance = geo.maxPullDistance,
                ReleaseDepth = geo.GetEffectiveReleaseDepth(),
                PullStartDepth = geo.pullStartDepth,
                LatchEnterDepth = geo.latchEnterDepth,
                SnapBackDuration = inst.Dynamics.snapBackDuration,
                SnapOvershoot = inst.Dynamics.snapOvershootBounce
            };
        }
    }
}
