using System;
using System.Collections.Generic;
using UnityEngine;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.Backends.PathA
{
    /// <summary>
    /// 目标材质的着色器家族分类结果。路径 A 的独立细分着色器只能「视觉匹配」Unity 内置家族，
    /// 因此 Auto 模式必须据此决定是否放行（第三方 / lilToon / Poiyomi 一律建议走路径 B）。
    /// </summary>
    internal enum SpsTugShaderFamily
    {
        /// <summary>材质或着色器引用丢失。</summary>
        Missing = 0,

        /// <summary>Unity 内置不透明家族（Standard / Standard (Specular setup) / Legacy Shaders/*）。</summary>
        UnityBuiltinOpaque = 1,

        /// <summary>Unity 内置透明 / 淡入家族：独立着色器无法还原混合模式，Auto 模式拒绝。</summary>
        UnityBuiltinAlpha = 2,

        /// <summary>lilToon 家族：需要源码级注入，Auto 模式建议路径 B。</summary>
        LilToon = 3,

        /// <summary>Poiyomi 家族：需要 ShaderOptimizer 补丁，Auto 模式建议路径 B。</summary>
        Poiyomi = 4,

        /// <summary>未知第三方 / 加密 / 冷门着色器。</summary>
        ThirdParty = 5,

        /// <summary>Unity 内置无光照家族（Unlit/*）：用 _SPS_UNLIT 变体可做到几乎零色差。</summary>
        UnityBuiltinUnlit = 6
    }

    /// <summary>
    /// 一次性收集目标材质的渲染外观信息，供后端克隆材质后逐项还原。
    /// </summary>
    internal struct SpsTugMaterialProfile
    {
        public SpsTugShaderFamily Family;
        public string ShaderName;
        public bool AlphaClip;
        public float Cutoff;
        public bool Transparent;
        public bool Unlit;

        public bool CanMatchVisually => Family == SpsTugShaderFamily.UnityBuiltinOpaque
                                        || Family == SpsTugShaderFamily.UnityBuiltinUnlit;
    }

    /// <summary>
    /// 着色器家族识别 + 跨着色器材质属性迁移（Standard / Legacy / Unlit → 我们的独立细分着色器）。
    ///
    /// 说明：路径 A 会为「被切分出来的动态子网格」换上一颗独立细分着色器，
    /// 但同一渲染器上静止区仍然使用用户的原始材质。因此只有原材质属于 Unity 内置家族时，
    /// 换材质才可能在视觉上蒙混过关；lilToon / Poiyomi / 未知第三方必须回退到路径 B，
    /// 由路径 B 在完全不改材质的前提下用形态键实现变形（docs/03 §3）。
    /// </summary>
    internal static class SpsTugShaderFamilyDetector
    {
        public const string LogPrefix = "[SPS Socket Tug]";

        public const string PropBaseMap = "_BaseMap";
        public const string PropBaseColor = "_BaseColor";
        public const string PropCutoff = "_Cutoff";
        public const string PropSmoothness = "_Smoothness";
        public const string PropMetallic = "_Metallic";
        public const string PropCull = "_Cull";

        // 源材质上常见的等价属性名（按优先级排列）
        private static readonly string[] AlbedoTextureNames = { "_BaseMap", "_MainTex", "_BaseColorMap", "_Tex", "_Texture" };
        private static readonly string[] BaseColorNames = { "_BaseColor", "_Color", "_TintColor", "_RendererColor" };
        private static readonly string[] CutoffNames = { "_Cutoff", "_AlphaCutoff", "_CutOff" };
        private static readonly string[] SmoothnessNames = { "_Smoothness", "_Glossiness", "_Gloss" };
        private static readonly string[] MetallicNames = { "_Metallic", "_Metalness" };
        private static readonly string[] CullNames = { "_Cull", "_Culling" };

        private static readonly HashSet<string> WarnedKeys = new HashSet<string>(StringComparer.Ordinal);

        // ------------------------------------------------------------------
        // 家族识别
        // ------------------------------------------------------------------
        public static SpsTugShaderFamily Classify(Material material, out string shaderName)
        {
            shaderName = string.Empty;
            if (material == null) return SpsTugShaderFamily.Missing;

            var shader = material.shader;
            if (shader == null) return SpsTugShaderFamily.Missing;

            shaderName = shader.name ?? string.Empty;

            if (SpsTugShaderLibrary.IsLilToon(shader)) return SpsTugShaderFamily.LilToon;
            if (SpsTugShaderLibrary.IsPoiyomi(shader)) return SpsTugShaderFamily.Poiyomi;

            if (!SpsTugShaderLibrary.IsUnityBuiltin(shader))
            {
                return SpsTugShaderFamily.ThirdParty;
            }

            var transparent = LooksTransparent(material);
            if (IsUnlitFamily(shaderName))
            {
                return transparent ? SpsTugShaderFamily.UnityBuiltinAlpha : SpsTugShaderFamily.UnityBuiltinUnlit;
            }

            return transparent ? SpsTugShaderFamily.UnityBuiltinAlpha : SpsTugShaderFamily.UnityBuiltinOpaque;
        }

        public static SpsTugMaterialProfile Analyze(Material material)
        {
            var profile = new SpsTugMaterialProfile
            {
                Family = Classify(material, out var resolvedName),
                Transparent = LooksTransparent(material),
                AlphaClip = DetectAlphaClip(material, out var cutoff),
                Cutoff = cutoff
            };

            profile.ShaderName = resolvedName ?? string.Empty;
            profile.Unlit = IsUnlitFamily(profile.ShaderName)
                            || profile.ShaderName.IndexOf("Unlit", StringComparison.OrdinalIgnoreCase) >= 0;

            return profile;
        }

        public static bool IsUnlitFamily(string shaderName)
        {
            if (string.IsNullOrEmpty(shaderName)) return false;
            return shaderName.StartsWith("Unlit/", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>是否为「透明 / 淡入」混合模式（独立不透明着色器无法还原，Auto 模式必须拒绝）。</summary>
        public static bool LooksTransparent(Material material)
        {
            if (material == null || material.shader == null) return false;

            var shaderName = material.shader.name ?? string.Empty;

            // 先排除 Alpha 裁剪（Cutout 属于不透明队列，可以用 _ALPHATEST_ON 完美还原）
            if (shaderName.IndexOf("Cutout", StringComparison.OrdinalIgnoreCase) >= 0) return false;

            if (material.HasProperty("_AlphaClip") && material.GetFloat("_AlphaClip") > 0.5f) return false;

            if (material.HasProperty("_Mode"))
            {
                // Unity Standard / Legacy：0=Opaque 1=Cutout 2=Fade 3=Transparent
                var mode = material.GetFloat("_Mode");
                if (mode >= 1.5f) return true;
                if (mode > 0.5f) return false;
            }

            if (shaderName.IndexOf("Transparent", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (shaderName.IndexOf("Fade", StringComparison.OrdinalIgnoreCase) >= 0) return true;

            return material.renderQueue >= 3000;
        }

        /// <summary>是否启用 Alpha 裁剪，并给出裁剪阈值。</summary>
        public static bool DetectAlphaClip(Material material, out float cutoff)
        {
            cutoff = 0.5f;
            if (material == null) return false;

            for (var i = 0; i < CutoffNames.Length; i++)
            {
                if (material.HasProperty(CutoffNames[i]))
                {
                    cutoff = Mathf.Clamp01(material.GetFloat(CutoffNames[i]));
                    break;
                }
            }

            var shader = material.shader;
            if (shader != null)
            {
                var shaderName = shader.name ?? string.Empty;
                if (shaderName.IndexOf("Cutout", StringComparison.OrdinalIgnoreCase) >= 0) return true;

                if (material.HasProperty("_AlphaClip") && material.GetFloat("_AlphaClip") > 0.5f) return true;

                if (material.HasProperty("_Mode"))
                {
                    var mode = material.GetFloat("_Mode");
                    if (mode > 0.5f && mode < 1.5f) return true;
                }

                // 第三方着色器常用：_Cutoff 存在且渲染队列落在 AlphaTest 区间
                var queue = material.renderQueue;
                if (queue >= 2450 && queue < 2500 && material.HasProperty(PropCutoff)) return true;
            }

            return false;
        }

        // ------------------------------------------------------------------
        // 属性迁移
        // ------------------------------------------------------------------
        /// <summary>
        /// 把原材质的「主色 / 主贴图 / 裁剪 / 光滑 / 金属 / 剔面」按常见属性名迁移到我们的独立着色器上。
        /// new Material(original) 已经复制了同名属性，这里补齐跨着色器命名差异（_MainTex → _BaseMap 等）。
        /// </summary>
        public static void CopyVisualProperties(Material source, Material destination)
        {
            if (source == null || destination == null) return;

            CopyTexture(source, destination, AlbedoTextureNames, PropBaseMap);
            CopyColor(source, destination, BaseColorNames, PropBaseColor);
            CopyFloat(source, destination, CutoffNames, PropCutoff);
            CopyFloat(source, destination, SmoothnessNames, PropSmoothness);
            CopyFloat(source, destination, MetallicNames, PropMetallic);
            CopyFloat(source, destination, CullNames, PropCull);
        }

        /// <summary>把分析结果套到克隆材质上（关键字 / 渲染队列 / 裁剪阈值）。</summary>
        public static void ApplyProfile(Material destination, in SpsTugMaterialProfile profile)
        {
            if (destination == null) return;

            SetKeyword(destination, "_SPS_UNLIT", profile.Unlit);

            var alphaClip = profile.AlphaClip;
            SetKeyword(destination, "_ALPHATEST_ON", alphaClip);
            if (alphaClip && destination.HasProperty(PropCutoff))
            {
                destination.SetFloat(PropCutoff, Mathf.Clamp(profile.Cutoff, 0.0001f, 0.9999f));
            }

            // 保持与原始材质一致的渲染队列：Alpha 裁剪固定 2450，其余回到静态不透明 2000
            destination.renderQueue = alphaClip ? 2450 : 2000;
        }

        public static void SetKeyword(Material material, string keyword, bool enabled)
        {
            if (material == null || string.IsNullOrEmpty(keyword)) return;
            if (enabled)
            {
                material.EnableKeyword(keyword);
            }
            else
            {
                material.DisableKeyword(keyword);
            }
        }

        // ------------------------------------------------------------------
        // 去重日志
        // ------------------------------------------------------------------
        public static void WarnOnce(string key, string message)
        {
            if (string.IsNullOrEmpty(key)) return;
            if (!WarnedKeys.Add(key)) return;
            Debug.LogWarning($"{LogPrefix} {message}");
        }

        // ------------------------------------------------------------------
        // 内部助手
        // ------------------------------------------------------------------
        private static void CopyTexture(Material source, Material destination, string[] candidates, string destinationName)
        {
            if (!destination.HasProperty(destinationName)) return;

            for (var i = 0; i < candidates.Length; i++)
            {
                var name = candidates[i];
                if (!source.HasProperty(name)) continue;

                var texture = source.GetTexture(name);
                if (texture == null) return;

                destination.SetTexture(destinationName, texture);
                destination.SetTextureScale(destinationName, source.GetTextureScale(name));
                destination.SetTextureOffset(destinationName, source.GetTextureOffset(name));
                return;
            }
        }

        private static void CopyColor(Material source, Material destination, string[] candidates, string destinationName)
        {
            if (!destination.HasProperty(destinationName)) return;

            for (var i = 0; i < candidates.Length; i++)
            {
                var name = candidates[i];
                if (!source.HasProperty(name)) continue;

                destination.SetColor(destinationName, source.GetColor(name));
                return;
            }
        }

        private static void CopyFloat(Material source, Material destination, string[] candidates, string destinationName)
        {
            if (!destination.HasProperty(destinationName)) return;

            for (var i = 0; i < candidates.Length; i++)
            {
                var name = candidates[i];
                if (!source.HasProperty(name)) continue;

                destination.SetFloat(destinationName, source.GetFloat(name));
                return;
            }
        }
    }
}
