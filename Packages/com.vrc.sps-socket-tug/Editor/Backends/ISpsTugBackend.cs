using System;
using System.Collections.Generic;
using UnityEngine;
using Vrc.SpsSocketTug.Editor.Backends.PathA;
using Vrc.SpsSocketTug.Editor.Backends.PathB;
using Vrc.SpsSocketTug.Editor.Backends.PathC;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.Backends
{
    /// <summary>
    /// 变形后端统一接口。每个后端只负责「把这次 Socket 的拉扯效果实现在网格 / 材质 / 骨骼上」，
    /// 并向动画生成器报告最终的动画绑定（<see cref="SpsTugAnimBinding"/>）。
    /// </summary>
    internal interface ISpsTugBackend
    {
        SpsTugBackendMode Mode { get; }

        /// <summary>人类可读名称（会显示在 Inspector 的已就绪横幅/日志里）。</summary>
        string DisplayName { get; }

        /// <summary>在 Auto 模式或用户强制选择后，判断当前资产条件下本后端能否工作。</summary>
        bool CanApply(SpsTugInstance inst, out string reason);

        /// <summary>
        /// 在 NDMF Transforming 阶段执行实际修改。
        /// 必须在结束时填写 <see cref="SpsTugInstance.Binding"/>。
        /// </summary>
        void Apply(SpsTugInstance inst, nadena.dev.ndmf.BuildContext ctx);
    }

    /// <summary>
    /// Auto 后端路由：按材质家族与网格条件选择最优路径。
    /// </summary>
    internal static class SpsTugBackendRouter
    {
        public static SpsTugBackendMode Resolve(SpsTugInstance inst)
        {
            var requested = inst.Component.backendMode;
            if (requested != SpsTugBackendMode.Auto && requested != SpsTugBackendMode.AutoAggressive)
            {
                return requested;
            }

            // Auto（保守）：
            //  · 只对「自带独立细分着色器也能像素可比」的 Unity 内置不透明/Unlit 材质自动选路径 A；
            //  · lilToon 虽有同源细分适配器，但会重编译大量着色器变体、且对透明/Cutout 组合更敏感，
            //    因此 Auto 不替用户做决定——想用请显式选 A，或用 Auto (Aggressive)。
            // Auto (Aggressive)：
            //  · 只要 CanApply 通过就选 A（lilToon 走同源细分），失败时管线会自动回退路径 B。
            if (requested == SpsTugBackendMode.Auto &&
                HasFamilyMaterial(inst, s => SpsTugShaderLibrary.IsLilToon(s) || SpsTugShaderLibrary.IsPoiyomi(s)))
            {
                return SpsTugBackendMode.BuildTimeSubdivBlendShape;
            }

            var pathA = Create(SpsTugBackendMode.GpuShaderTessellation);
            if (pathA != null && pathA.CanApply(inst, out _))
            {
                return SpsTugBackendMode.GpuShaderTessellation;
            }

            return SpsTugBackendMode.BuildTimeSubdivBlendShape;
        }

        /// <summary>目标材质是否属于某个着色器家族（供 Auto 保守路由使用）。</summary>
        private static bool HasFamilyMaterial(SpsTugInstance inst, System.Func<Shader, bool> predicate)
        {
            var renderer = inst != null ? inst.Renderer : null;
            var materials = renderer != null ? renderer.sharedMaterials : null;
            if (materials == null || materials.Length == 0) return false;

            foreach (var mat in materials)
            {
                if (mat != null && mat.shader != null && predicate(mat.shader)) return true;
            }

            return false;
        }

        public static ISpsTugBackend Create(SpsTugBackendMode mode)
        {
            switch (mode)
            {
                case SpsTugBackendMode.GpuShaderTessellation:
                    return new PathA_GpuTessellationBackend();
                case SpsTugBackendMode.BuildTimeSubdivBlendShape:
                    return new PathB_SubdivBlendShapeBackend();
                case SpsTugBackendMode.ProceduralBonePhysBone:
                    return new PathC_ProceduralBoneBackend();
                default:
                    return null;
            }
        }
    }
}
