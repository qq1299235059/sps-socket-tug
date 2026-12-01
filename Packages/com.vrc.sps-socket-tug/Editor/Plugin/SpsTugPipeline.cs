using System;
using System.Collections.Generic;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEngine;
using Vrc.SpsSocketTug.Editor.Backends;
using Vrc.SpsSocketTug.Editor.Core;
using Vrc.SpsSocketTug.Editor.VrcFuryInterop;
using Object = UnityEngine.Object;

namespace Vrc.SpsSocketTug.Editor.Plugin
{
    /// <summary>
    /// SPS Socket Tug 的构建管线编排器。
    ///
    /// Generating：
    ///   校验 → 解析 Socket 几何 / 遮罩 → 选择后端 → 创建 FX 控制器 → 创建 VRCFury FullController 参数桥接。
    /// Transforming（Modular Avatar 之后）：
    ///   执行后端（网格 / 材质 / 骨骼改动）→ 填充 FX 动画曲线 → 销毁 IEditorOnly 组件。
    /// Optimizing：
    ///   兜底清理所有残留组件，保证通过 VRChat 上传白名单校验。
    /// </summary>
    internal static class SpsTugPipeline
    {
        private const string LogPrefix = SpsTugValidator.LogPrefix;

        public static void Generating(BuildContext ctx)
        {
            var state = ctx.GetState<SpsTugBuildState>();
            if (state.GeneratingDone) return;
            state.GeneratingDone = true;

            var root = ctx.AvatarRootObject;
            var components = root.GetComponentsInChildren<SpsSocketTugComponent>(true);
            if (components.Length == 0) return;

            foreach (var comp in components)
            {
                if (comp == null || !comp.enabled || !comp.gameObject.activeInHierarchy)
                {
                    if (comp != null)
                    {
                        Debug.Log($"{LogPrefix} 组件已禁用，跳过构建：{SpsTugValidator.Describe(comp)}");
                    }
                    continue;
                }

                var diag = SpsTugValidator.Validate(comp);
                foreach (var warning in diag.Warnings)
                {
                    Debug.LogWarning($"{LogPrefix} {warning}");
                }

                if (diag.HasErrors)
                {
                    Debug.LogError($"{LogPrefix} 配置错误，已跳过该组件：\n{diag.Join()}");
                    continue;
                }

                try
                {
                    BuildInstance(ctx, state, comp);
                }
                catch (Exception e)
                {
                    Debug.LogError($"{LogPrefix} 初始化失败（{SpsTugValidator.Describe(comp)}）：{e}");
                }
            }
        }

        private static void BuildInstance(BuildContext ctx, SpsTugBuildState state, SpsSocketTugComponent comp)
        {
            var id = (state.Instances.Count + 1).ToString("D2");
            var renderer = comp.targetMesh;

            var instance = new SpsTugInstance
            {
                Id = id,
                Component = comp,
                AvatarRoot = ctx.AvatarRootObject,
                Renderer = renderer,
                Mesh = renderer.sharedMesh
            };

            if (!SpsTugSocketResolver.TryResolve(comp, renderer, out var socket, out var error))
            {
                Debug.LogError($"{LogPrefix} {error}");
                return;
            }

            instance.Socket = socket;

            if (comp.geometry.overrideSocketAxis)
            {
                socket.OriginLocal += comp.geometry.localOriginOffset;
                var axis = comp.geometry.localOutwardAxis.sqrMagnitude > 1e-8f
                    ? comp.geometry.localOutwardAxis
                    : Vector3.forward;
                socket.OutwardAxisLocal = axis.normalized;
            }

            instance.Mask = SpsTugMask.Load(comp.stretchMask, comp.maskChannelMode);
            if (comp.geometry.autoDetectAxisPolarity && !comp.geometry.overrideSocketAxis)
            {
                SpsTugSocketResolver.ApplyAutoPolarity(socket, instance.Mask, renderer.sharedMesh, renderer.transform);
            }

            if (comp.geometry.invertOutwardAxis)
            {
                socket.OutwardAxisLocal = -socket.OutwardAxisLocal;
            }

            instance.SubmeshIndex = comp.tessellation.autoDetectSubmeshIndex
                ? SpsTugMeshUtil.FindActiveSubmesh(renderer.sharedMesh, instance.Mask, comp.tessellation.manualSubmeshIndex)
                : Mathf.Clamp(comp.tessellation.manualSubmeshIndex, 0, Mathf.Max(0, renderer.sharedMesh.subMeshCount - 1));

            if (!instance.Mask.HasActiveArea)
            {
                Debug.LogWarning($"{LogPrefix} 遮罩「{comp.stretchMask.name}」全黑，将不会产生任何变形。");
            }
            else if (!instance.Mask.HasPullArea)
            {
                Debug.LogWarning($"{LogPrefix} 遮罩「{comp.stretchMask.name}」只绘制了 B（细分缓冲）通道，" +
                                 "没有 R（牵引）或 G（唇缘收束）权重，实际不会产生任何形变。");
            }

            instance.ResolvedBackend = SpsTugBackendRouter.Resolve(instance);

            var controller = TugAnimatorGenerator.CreateController($"SPS_Tug_{instance.AvatarRoot.name}_{id}");
            instance.Controller = new AnimatorControllerHolder
            {
                Controller = controller,
                Name = controller.name
            };

            instance.BlendShapeSettings = comp.blendShapes;
            instance.Bridge = VrcFuryBridge.CreateBridge(instance, comp.transform);

            state.Instances.Add(instance);

            Debug.Log($"{LogPrefix} 已接入 Socket「{socket.DisplayName}」→ 网格「{renderer.name}」" +
                      $"，后端：{instance.ResolvedBackend}，遮罩：{instance.Mask.Width}×{instance.Mask.Height}。");
        }

        public static void Transforming(BuildContext ctx)
        {
            var state = ctx.GetState<SpsTugBuildState>();
            if (state.TransformingDone) return;
            state.TransformingDone = true;

            foreach (var instance in state.Instances)
            {
                if (instance.Component == null) continue;

                try
                {
                    // Modular Avatar / 其他插件可能在本插件的 Generating 与 Transforming 之间移动了
                    // Socket 或骨骼，因此这里重新解算一次几何，保证坐标是最新的最终姿态。
                    RefreshSocketGeometry(instance);

                    var backend = SpsTugBackendRouter.Create(instance.ResolvedBackend);
                    if (backend == null)
                    {
                        Debug.LogError($"{LogPrefix} 未找到后端 {instance.ResolvedBackend}");
                        continue;
                    }

                    if (!backend.CanApply(instance, out var reason))
                    {
                        Debug.LogError($"{LogPrefix} 后端 {backend.DisplayName} 无法应用：{reason}");
                        continue;
                    }

                    backend.Apply(instance, ctx);
                    TugAnimatorGenerator.Build(instance.Controller.Controller, instance);
                    instance.Applied = true;

                    Debug.Log($"{LogPrefix} 变形资产已生成（{backend.DisplayName}）。");
                }
                catch (Exception e)
                {
                    Debug.LogError($"{LogPrefix} 后端执行失败（{instance.ResolvedBackend}）：{e}");

                    // 路径 A 的着色器准备在改网格之前完成，因此这里回退是安全的：
                    // 一旦细分着色器拿不到/生成失败，自动降级到「零材质侵入」的路径 B，避免「什么都没发生」。
                    if (instance.ResolvedBackend == SpsTugBackendMode.GpuShaderTessellation)
                    {
                        TryFallbackToPathB(instance, ctx);
                    }
                }
            }

            // 铁律 #2：IEditorOnly 组件必须在本阶段全部清除
            foreach (var instance in state.Instances)
            {
                if (instance.Component != null)
                {
                    Object.DestroyImmediate(instance.Component);
                    instance.Component = null;
                }
            }

            state.Instances.Clear();
        }

        /// <summary>Path A failure fallback: downgrade to Path B (zero material invasion).</summary>
        private static void TryFallbackToPathB(SpsTugInstance instance, BuildContext ctx)
        {
            try
            {
                var fallback = SpsTugBackendRouter.Create(SpsTugBackendMode.BuildTimeSubdivBlendShape);
                if (fallback == null) return;

                if (!fallback.CanApply(instance, out var reason))
                {
                    Debug.LogError($"{LogPrefix} fallback to Path B failed: {reason}");
                    return;
                }

                Debug.LogWarning($"{LogPrefix} Path A failed, falling back to Path B (Build-Time Subdiv + BlendShapes).");
                fallback.Apply(instance, ctx);
                TugAnimatorGenerator.Build(instance.Controller.Controller, instance);
                instance.Applied = true;
                instance.ResolvedBackend = SpsTugBackendMode.BuildTimeSubdivBlendShape;
            }
            catch (Exception e)
            {
                Debug.LogError($"{LogPrefix} fallback to Path B threw: {e}");
            }
        }
        /// <summary>在 Transforming 阶段重新解算 Socket 几何（此时 MA 已完成骨骼/网格合并）。</summary>
        private static void RefreshSocketGeometry(SpsTugInstance instance)
        {
            var comp = instance.Component;
            if (comp == null || instance.Renderer == null) return;

            if (!SpsTugSocketResolver.TryResolve(comp, instance.Renderer, out var socket, out var error))
            {
                Debug.LogWarning($"{LogPrefix} 无法重新解算 Socket 几何（沿用 Generating 阶段结果）：{error}");
                return;
            }

            if (comp.geometry.overrideSocketAxis)
            {
                socket.OriginLocal += comp.geometry.localOriginOffset;
                var axis = comp.geometry.localOutwardAxis.sqrMagnitude > 1e-8f
                    ? comp.geometry.localOutwardAxis
                    : Vector3.forward;
                socket.OutwardAxisLocal = axis.normalized;
            }
            else if (comp.geometry.autoDetectAxisPolarity)
            {
                SpsTugSocketResolver.ApplyAutoPolarity(socket, instance.Mask,
                    instance.Renderer.sharedMesh, instance.Renderer.transform);
            }

            if (comp.geometry.invertOutwardAxis)
            {
                socket.OutwardAxisLocal = -socket.OutwardAxisLocal;
            }

            instance.Socket = socket;
        }

        /// <summary>兜底清理：任何因异常而未销毁的配置组件都在这里移除，避免上传白名单报错。</summary>
        public static void Cleanup(BuildContext ctx)
        {
            var leftovers = ctx.AvatarRootObject.GetComponentsInChildren<SpsSocketTugComponent>(true);
            foreach (var leftover in leftovers)
            {
                if (leftover == null) continue;
                Debug.LogWarning($"{LogPrefix} 清理未处理的组件：{SpsTugValidator.Describe(leftover)}");
                Object.DestroyImmediate(leftover);
            }
        }
    }
}
