using System;
using UnityEngine;
using Vrc.SpsSocketTug.Editor.CommonMesh;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.Backends.PathA
{
    /// <summary>
    /// 着色器家族识别与着色器资产查找。
    /// </summary>
    internal static class SpsTugShaderLibrary
    {
        public const string StandaloneShaderName = "Hidden/SpsSocketTug/Standalone Tessellated";
        public const string LilToonTessShaderName = "Hidden/SpsSocketTug/lilToon Tessellated Opaque";
        public const string PoiyomiPatchedPrefix = "Hidden/SpsSocketTug/PoiPatched_";

        /// <summary>
        /// 路径 A（GPU 硬件曲面细分）全局启用开关（关闭时 Auto 模式不会选中路径 A，并直接走路径 B）。
        /// </summary>
        public static bool PathAImplemented { get; set; } = true;

        /// <summary>
        /// 清空路径 A 生成的所有同源细分着色器缓存目录（含当前路径与旧版迁移路径）。
        /// </summary>
        public static bool ClearAllShaderCaches()
        {
            var deleted = false;
            deleted |= LilToonTessShaderGenerator.ClearCache();
            deleted |= PoiyomiTessShaderGenerator.ClearCache();

            if (UnityEditor.AssetDatabase.IsValidFolder(SpsTugConstants.GeneratedFolder)
                && UnityEditor.AssetDatabase.DeleteAsset(SpsTugConstants.GeneratedFolder))
            {
                deleted = true;
            }

            if (UnityEditor.AssetDatabase.IsValidFolder(SpsTugConstants.LegacyGeneratedFolder)
                && UnityEditor.AssetDatabase.DeleteAsset(SpsTugConstants.LegacyGeneratedFolder))
            {
                deleted = true;
            }

            if (deleted)
            {
                UnityEditor.AssetDatabase.Refresh();
            }

            return deleted;
        }

        public static Shader FindStandaloneShader()
        {
            return Shader.Find(StandaloneShaderName);
        }

        public static bool IsLilToon(Shader shader)
        {
            if (shader == null) return false;
            var name = shader.name ?? string.Empty;
            return name.IndexOf("lilToon", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static bool IsPoiyomi(Shader shader)
        {
            if (shader == null) return false;
            var name = shader.name ?? string.Empty;
            return name.IndexOf("poiyomi", StringComparison.OrdinalIgnoreCase) >= 0
                   || name.IndexOf("poi/", StringComparison.OrdinalIgnoreCase) >= 0
                   || name.StartsWith("Hidden/Locked/Poi", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>是否为无法安全注入 Hull/Domain 的未知第三方着色器。</summary>
        public static bool IsUnknownThirdParty(Shader shader)
        {
            if (shader == null) return true;
            return !IsLilToon(shader) && !IsPoiyomi(shader) && !IsUnityBuiltin(shader);
        }

        public static bool IsUnityBuiltin(Shader shader)
        {
            if (shader == null) return false;
            var name = shader.name ?? string.Empty;
            return name.StartsWith("Standard", StringComparison.OrdinalIgnoreCase)
                   || name.StartsWith("Legacy Shaders/", StringComparison.OrdinalIgnoreCase)
                   || name.StartsWith("Unlit/", StringComparison.OrdinalIgnoreCase)
                   || name.StartsWith("Sprites/", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// 路径 A：DX11 硬件曲面细分（Hull / Domain）着色器变形。
    ///
    /// 实现方式（与 docs/03 §1.1、docs/04 §1 一致）：
    ///  1. 克隆目标网格，做「原地子网格切分」：遮罩命中区 + 一圈零遮罩缓冲环被移到新追加的 Submesh，
    ///     其余三角面原封不动留在原 Submesh。全程只改索引缓冲，顶点 / 骨骼权重 / 形态键零改动，
    ///     因此光照探针、Anchor Override、包围盒、既有形态键动画全部天然继承，不会出现色块补丁。
    ///  2. 为新的动态 Submesh 克隆一份原材质（100% 属性拷贝），只把 shader 换成
    ///     Hidden/SpsSocketTug/Standalone Tessellated，并把遮罩 / Socket 轴向 / 全部几何参数写进材质。
    ///  3. 填写 <see cref="SpsTugAnimBinding"/>，由 TugAnimatorGenerator 写入 _SPSPullLatch / _SPSDepth /
    ///     _SPSPlugRadius / _SPSSignedVel 四条曲线。
    ///
    /// 视觉安全性：独立着色器只对 Unity 内置家族（Standard / Unlit / Legacy）做近似还原；
    /// lilToon / Poiyomi / 未知第三方在 Auto 模式下会被本后端主动拒绝并回退到零材质侵入的路径 B。
    /// </summary>
    internal sealed class PathA_GpuTessellationBackend : ISpsTugBackend
    {
        private const string LogPrefix = SpsTugShaderFamilyDetector.LogPrefix;

        public SpsTugBackendMode Mode => SpsTugBackendMode.GpuShaderTessellation;

        public string DisplayName => "GPU Hardware Tessellation (DX11 Hull/Domain, 独立细分着色器)";

        // ==================================================================
        // 前置条件
        // ==================================================================
        public bool CanApply(SpsTugInstance inst, out string reason)
        {
            reason = null;

            if (inst == null)
            {
                reason = "实例为空";
                return false;
            }

            if (!SpsTugShaderLibrary.PathAImplemented)
            {
                reason = "路径 A 已在本次构建中被禁用（着色器缺失或已熔断），自动改走路径 B";
                return false;
            }

            var renderer = inst.Renderer;
            if (renderer == null)
            {
                reason = "缺少目标 SkinnedMeshRenderer（目标网格未指定或已被删除）";
                return false;
            }

            var mesh = renderer.sharedMesh;
            if (mesh == null)
            {
                reason = "目标渲染器没有网格（Renderer.sharedMesh 为空）";
                return false;
            }

            if (!SpsTugMeshUtil.IsReadable(mesh))
            {
                reason = "目标网格未勾选 Read/Write Enabled，构建期无法读取索引与 UV";
                return false;
            }

            if (inst.Mask == null)
            {
                reason = "遮罩贴图未成功解码";
                return false;
            }

            var materials = renderer.sharedMaterials;
            if (materials == null || materials.Length == 0)
            {
                reason = "目标渲染器没有任何材质球";
                return false;
            }

            var submeshIndex = ResolveSubmeshIndex(inst, mesh, materials.Length);
            var sourceMaterial = materials[submeshIndex];
            if (sourceMaterial == null)
            {
                reason = $"Submesh {submeshIndex} 的材质槽为空（Missing Material）";
                return false;
            }

            if (sourceMaterial.shader == null)
            {
                reason = $"材质「{sourceMaterial.name}」的着色器为空（Missing Shader）";
                return false;
            }

            var lilToonAdapterReady = SpsTugShaderLibrary.IsLilToon(sourceMaterial.shader)
                                      && LilToonTessShaderGenerator.IsAvailable;
            var poiyomiAdapterReady = SpsTugShaderLibrary.IsPoiyomi(sourceMaterial.shader)
                                      && PoiyomiTessShaderGenerator.IsTemplateReady
                                      && PoiyomiTessShaderGenerator.CanAdapt(sourceMaterial);

            if (!lilToonAdapterReady && !poiyomiAdapterReady && SpsTugShaderLibrary.FindStandaloneShader() == null)
            {
                reason = "未找到内置细分着色器 Hidden/SpsSocketTug/Standalone Tessellated" +
                         "（请确认本包 Shaders/Templates 目录已正确导入，且构建未被裁剪）";
                return false;
            }

            if (!SubmeshIsolationProcessor.HasActiveCoverage(mesh, inst.Mask, submeshIndex, out var coverageReason))
            {
                reason = coverageReason;
                return false;
            }

            var profile = SpsTugShaderFamilyDetector.Analyze(sourceMaterial);
            var forced = IsForcedByUser(inst);

            switch (profile.Family)
            {
                case SpsTugShaderFamily.UnityBuiltinOpaque:
                case SpsTugShaderFamily.UnityBuiltinUnlit:
                    return true;

                case SpsTugShaderFamily.UnityBuiltinAlpha:
                    if (forced)
                    {
                        SpsTugShaderFamilyDetector.WarnOnce(
                            "forced-alpha:" + profile.ShaderName,
                            $"已强制使用路径 A，但目标材质「{sourceMaterial.name}」的着色器「{profile.ShaderName}」" +
                            "是透明/淡入混合模式；独立细分着色器只能还原不透明与 Alpha 裁剪外观，最终效果为近似值。" +
                            "若出现色差或半透明丢失，请把后端改回 Auto（会自动使用路径 B）。");
                        return true;
                    }

                    reason = $"目标材质「{sourceMaterial.name}」的着色器「{profile.ShaderName}」是透明/淡入混合模式，" +
                             "内置细分着色器无法还原其混合方式，为保证 100% 视觉一致建议改用路径 B（构建期预细分 + 形态键）";
                    return false;

                case SpsTugShaderFamily.LilToon:
                    // lilToon 有专属的「同源细分」适配器：直接复用 lilToon 自带的细分 Pass，
                    // 只在 domain 里插入形变，光照/描边/MatCap 全部由原着色器执行 → 100% 同源。
                    if (LilToonTessShaderGenerator.IsAvailable)
                    {
                        return true;
                    }

                    if (forced)
                    {
                        SpsTugShaderFamilyDetector.WarnOnce(
                            "forced:" + profile.ShaderName,
                            $"已强制使用路径 A，但当前 lilToon 版本没有可用的同源细分变体" +
                            $"（需要 lts_tess*.shader，检测到版本 {LilToonTessShaderGenerator.LilToonVersion}）；" +
                            "将退回独立细分着色器，外观为近似值。建议把后端改回 Auto。");
                        return true;
                    }

                    reason = $"检测到 lilToon 材质「{sourceMaterial.name}」，但当前 lilToon 版本缺少可用的同源细分变体" +
                             "（lts_tess*.shader）。Auto 模式改用路径 B（完全保留原材质）";
                    return false;

                case SpsTugShaderFamily.Poiyomi:
                    // Poiyomi 同源细分适配器：直接对原着色器（解锁版或 Thry 锁定版）注入 Hull/Domain 包装器，
                    // Domain 仅改顶点位置并保留原始法线，随后调用原 vert() → 光照/描边/MatCap 100% 同源。
                    if (PoiyomiTessShaderGenerator.IsTemplateReady && PoiyomiTessShaderGenerator.CanAdapt(sourceMaterial))
                    {
                        return true;
                    }

                    if (forced)
                    {
                        SpsTugShaderFamilyDetector.WarnOnce(
                            "forced:" + profile.ShaderName,
                            $"已强制使用路径 A，但无法定位 Poiyomi 着色器「{profile.ShaderName}」的源文件以生成同源细分；" +
                            "将退回独立细分着色器（外观为近似值）。若出现色差请把后端改回 Auto。");
                        return true;
                    }

                    reason = $"检测到 Poiyomi 材质「{sourceMaterial.name}」，但无法定位其着色器源文件以生成同源细分，" +
                             "Auto 模式推荐路径 B（Build-Time Subdiv + BlendShapes，完全保留原材质）";
                    return false;

                case SpsTugShaderFamily.ThirdParty:
                    if (forced)
                    {
                        SpsTugShaderFamilyDetector.WarnOnce(
                            "forced:" + profile.ShaderName,
                            $"已强制使用路径 A，但目标着色器「{profile.ShaderName}」不是 Unity 内置家族；" +
                            "独立细分着色器对其外观只能做近似还原（像素级一致性无保证）。" +
                            "若出现明显色差，请把后端改回 Auto（会自动使用路径 B）。");
                        return true;
                    }

                    reason = $"目标着色器「{profile.ShaderName}」不是 Unity 内置家族，独立细分着色器只能做近似还原，" +
                             "Auto 模式推荐路径 B（完全保留原始材质与着色器）";
                    return false;

                default:
                    reason = "目标材质的着色器引用丢失（Missing Shader）";
                    return false;
            }
        }

        // ==================================================================
        // 实际执行
        // ==================================================================
        public void Apply(SpsTugInstance inst, nadena.dev.ndmf.BuildContext ctx)
        {
            if (inst == null) throw new ArgumentNullException(nameof(inst));

            if (!CanApply(inst, out var reason))
            {
                throw new InvalidOperationException($"路径 A（GPU 硬件曲面细分）无法应用：{reason}");
            }

            var renderer = inst.Renderer;
            var sourceMesh = renderer.sharedMesh;
            var geometry = inst.Geometry;

            var materials = renderer.sharedMaterials;
            var submeshIndex = ResolveSubmeshIndex(inst, sourceMesh, materials.Length);
            var sourceMaterial = materials[Mathf.Clamp(submeshIndex, 0, materials.Length - 1)];
            var profile = SpsTugShaderFamilyDetector.Analyze(sourceMaterial);

            // ---- 0. 先把着色器准备好（失败时还没有改动任何渲染器状态，可安全回退路径 B）----
            Shader targetShader = null;
            var sameSourceAdapted = false;

            if (profile.Family == SpsTugShaderFamily.LilToon)
            {
                // 同源路线：复用 lilToon 自己的细分 Pass，只在 domain 里插入形变 → 与原材质 100% 同源。
                targetShader = LilToonTessShaderGenerator.GetOrCreate(sourceMaterial, out var lilError);
                if (targetShader != null)
                {
                    sameSourceAdapted = true;
                    Debug.Log($"{LogPrefix} 已生成 lilToon 同源细分着色器「{targetShader.name}」" +
                              $"（lilToon {LilToonTessShaderGenerator.LilToonVersion}）。");
                }
                else
                {
                    Debug.LogWarning($"{LogPrefix} lilToon 同源细分着色器生成失败，退回独立细分着色器（外观为近似值）：{lilError}");
                }
            }
            else if (profile.Family == SpsTugShaderFamily.Poiyomi)
            {
                // 同源路线：直接包装 Poiyomi 源着色器（锁定版/解锁版通用）的各 Pass，保留全部材质参数与原始法线。
                targetShader = PoiyomiTessShaderGenerator.GetOrCreate(sourceMaterial, out var poiError);
                if (targetShader != null)
                {
                    sameSourceAdapted = true;
                    Debug.Log($"{LogPrefix} 已生成 Poiyomi 同源细分着色器「{targetShader.name}」（源：{profile.ShaderName}）。");
                }
                else
                {
                    Debug.LogWarning($"{LogPrefix} Poiyomi 同源细分着色器生成失败，退回独立细分着色器（外观为近似值）：{poiError}");
                }
            }

            if (targetShader == null)
            {
                targetShader = SpsTugShaderLibrary.FindStandaloneShader();
            }

            if (targetShader == null)
            {
                throw new InvalidOperationException("未找到任何可用的细分着色器（独立着色器与 lilToon/Poiyomi 同源适配器均不可用）");
            }

            // ---- 1. 克隆网格（绝对不碰用户的源 FBX）----
            var mesh = SpsTugMeshUtil.Clone(sourceMesh, "_SpsTugTess_" + inst.Id);
            if (mesh == null)
            {
                throw new InvalidOperationException($"网格克隆失败：{sourceMesh.name}");
            }

            mesh.name = sourceMesh.name + "_SpsTugTess_" + inst.Id;

            // ---- 2. 原地子网格切分（纯索引手术）----
            var plan = SubmeshIsolationProcessor.BuildPlan(mesh, inst.Mask, submeshIndex);
            if (!plan.Success)
            {
                UnityEngine.Object.DestroyImmediate(mesh);
                throw new InvalidOperationException($"子网格切分失败：{plan.Reason}");
            }

            var tugSubmeshIndex = SubmeshIsolationProcessor.Apply(mesh, plan);

            if (plan.RemainingTriangleCount == 0)
            {
                Debug.LogWarning($"{LogPrefix} 遮罩覆盖了整个 Submesh {submeshIndex}（{plan.TotalTriangleCount} 面），" +
                                 "将对整块开启细分，GPU 开销较高；建议把遮罩画成只覆盖 Socket 周围的局部区域。");
            }

            if (plan.BoundaryLeakVertices > 0)
            {
                Debug.LogWarning($"{LogPrefix} 遮罩的牵引通道（R/G）扩散到了细分通道（B）之外的 {plan.BoundaryLeakVertices} 个边界顶点上，" +
                                 "切分接缝处可能出现一条极窄的折痕；建议让 B 通道的范围略大于 R/G 通道。");
            }

            // ---- 3. 克隆材质并换上已经准备好的细分着色器 ----
            // new Material(original)：100% 属性拷贝；随后换 shader
            var tugMaterial = new Material(sourceMaterial)
            {
                name = sourceMaterial.name + "_SpsTugTess_" + inst.Id
            };

            tugMaterial.shader = targetShader;

            if (!sameSourceAdapted)
            {
                SpsTugShaderFamilyDetector.CopyVisualProperties(sourceMaterial, tugMaterial);
                SpsTugShaderFamilyDetector.ApplyProfile(tugMaterial, profile);
            }

            WriteDeformationProperties(tugMaterial, inst);

            // ---- 3b. 尊重「Pass 同步」开关 ----
            // ShadowCaster：关掉后切分出来的细分补丁不投影（与原身体的重叠阴影由原 submesh 负责）。
            // FORWARD_OUTLINE / Outline：分别对应 lilToon 与 Poiyomi 的描边 Pass 名。
            tugMaterial.SetShaderPassEnabled("ShadowCaster", inst.Tessellation.syncShadowCasterPass);
            tugMaterial.SetShaderPassEnabled("FORWARD_OUTLINE", inst.Tessellation.syncOutlinePass);
            tugMaterial.SetShaderPassEnabled("FORWARD_ADD_OUTLINE", inst.Tessellation.syncOutlinePass);
            tugMaterial.SetShaderPassEnabled("Outline", inst.Tessellation.syncOutlinePass);
            tugMaterial.SetShaderPassEnabled("OutlineTwo", inst.Tessellation.syncOutlinePass);

            // ---- 4. 材质槽重新排布（必要时补齐空槽，避免出现 Missing Material）----
            var requiredSlots = Mathf.Max(materials.Length, mesh.subMeshCount);
            var newMaterials = new Material[requiredSlots];
            for (var i = 0; i < requiredSlots; i++)
            {
                newMaterials[i] = i < materials.Length && materials[i] != null ? materials[i] : sourceMaterial;
            }

            newMaterials[tugSubmeshIndex] = tugMaterial;

            // ---- 5. 落盘：网格 + 材质 + 遮罩线性贴图 ----
            SaveAssetBestEffort(ctx, mesh);
            SaveAssetBestEffort(ctx, tugMaterial);
            if (inst.Mask.LinearTexture != null)
            {
                SaveAssetBestEffort(ctx, inst.Mask.LinearTexture);
            }

            renderer.sharedMesh = mesh;
            renderer.sharedMaterials = newMaterials;

            inst.Mesh = mesh;
            inst.SubmeshIndex = tugSubmeshIndex;

            // ---- 6. 动画绑定（TugAnimatorGenerator 负责写入全部曲线）----
            inst.Binding = new SpsTugAnimBinding
            {
                Kind = SpsTugTargetKind.MaterialProperties,
                Renderer = renderer,
                MaxPullDistance = geometry.maxPullDistance,
                ReleaseDepth = geometry.GetEffectiveReleaseDepth(),
                PullStartDepth = geometry.pullStartDepth,
                LatchEnterDepth = geometry.latchEnterDepth,
                SnapBackDuration = inst.Dynamics.snapBackDuration,
                SnapOvershoot = inst.Dynamics.snapOvershootBounce,
                VelocityEnabled = inst.Dynamics.enableVelocityFriction,
                RadiusEnabled = true
            };

            // ---- 7. 一切就绪后才允许 Auto 继续选中路径 A ----
            SpsTugShaderLibrary.PathAImplemented = true;

            Debug.Log($"{LogPrefix} 路径 A 已生成：{plan.Describe()}；" +
                      $"细分材质「{tugMaterial.name}」（原着色器「{profile.ShaderName}」，" +
                      $"最大细分 {Mathf.Clamp(inst.Tessellation.maxTessellationFactor, 1f, 24f):0.#}x）。");
        }

        // ==================================================================
        // 材质参数写入
        // ==================================================================
        private static void WriteDeformationProperties(Material material, SpsTugInstance inst)
        {
            var geometry = inst.Geometry;
            var dynamics = inst.Dynamics;
            var tessellation = inst.Tessellation;

            if (material.HasProperty("_StretchMaskTex"))
            {
                material.SetTexture("_StretchMaskTex", inst.Mask.LinearTexture);
            }

            var origin = inst.Socket != null ? inst.Socket.OriginLocal : Vector3.zero;
            var axis = inst.Socket != null ? inst.Socket.OutwardAxisLocal : Vector3.forward;

            // Unity 渲染有骨骼蒙皮的 SkinnedMeshRenderer 时，Shader 中的 unity_ObjectToWorld
            // 实际是 rootBone.localToWorldMatrix（如 Hips），而非 renderer.transform（如 Body 常带 -90° X 旋转）。
            // 换算到 rootBone 局部空间可保证 GPU 细分拉扯方向与世界坐标完全一致。
            var smr = inst.Renderer;
            if (smr != null && smr.rootBone != null && smr.bones != null && smr.bones.Length > 0)
            {
                var worldOrigin = smr.transform.TransformPoint(origin);
                var worldAxis = smr.transform.TransformDirection(axis).normalized;
                origin = smr.rootBone.InverseTransformPoint(worldOrigin);
                axis = smr.rootBone.InverseTransformDirection(worldAxis).normalized;
            }

            SetVectorIfPresent(material, "_SocketLocalOrigin", new Vector4(origin.x, origin.y, origin.z, 1f));
            SetVectorIfPresent(material, "_SocketLocalAxis", new Vector4(axis.x, axis.y, axis.z, 0f));

            SetFloatIfPresent(material, "_MaxPullDist", geometry.maxPullDistance);
            SetFloatIfPresent(material, "_StartPullDepth", geometry.pullStartDepth);
            SetFloatIfPresent(material, "_ReleaseDepth", geometry.GetEffectiveReleaseDepth());
            SetFloatIfPresent(material, "_FalloffPower", geometry.falloffPower);
            SetFloatIfPresent(material, "_PinchStrength", Mathf.Clamp01(geometry.rimPinchStrength));
            SetFloatIfPresent(material, "_VelPullFactor", dynamics.velocityPullBoost);
            SetFloatIfPresent(material, "_VelocityPullFactor", dynamics.velocityPullBoost);
            SetFloatIfPresent(material, "_PushInStrength", Mathf.Clamp01(dynamics.pushInStrength));
            SetFloatIfPresent(material, "_RefPlugRadius", Mathf.Max(1e-4f, geometry.referencePlugRadius));
            SetFloatIfPresent(material, "_ScaleByRadius", geometry.scaleByPlugRadius ? 1f : 0f);
            SetFloatIfPresent(material, "_MaxTessFactor", Mathf.Clamp(tessellation.maxTessellationFactor, 1f, 24f));
            SetFloatIfPresent(material, "_PhongStrength", Mathf.Clamp01(tessellation.phongSmoothing));

            // inst.Mask.LinearTexture 的 RGBA 已经是解码后的语义（R=牵引 G=收束 B=细分 A=刚度），
            // 因此这里固定使用「四通道模式」，绝不能再用单通道自动推导。
            SetFloatIfPresent(material, "_MaskChannelMode", 1f);

            // 动态参数的初始值（随后由 FX 动画层接管）
            SetFloatIfPresent(material, "_SPSPullLatch", 0f);
            SetFloatIfPresent(material, "_SPSDepth", 1f);
            SetFloatIfPresent(material, "_SPSPlugRadius", Mathf.Max(1e-4f, geometry.referencePlugRadius));
            SetFloatIfPresent(material, "_SPSSignedVel", 0f);
        }

        private static void SetFloatIfPresent(Material material, string property, float value)
        {
            if (material.HasProperty(property)) material.SetFloat(property, value);
        }

        private static void SetVectorIfPresent(Material material, string property, Vector4 value)
        {
            if (material.HasProperty(property)) material.SetVector(property, value);
        }

        // ==================================================================
        // 辅助
        // ==================================================================
        private static bool IsForcedByUser(SpsTugInstance inst)
        {
            return inst.Component != null && inst.Component.backendMode == SpsTugBackendMode.GpuShaderTessellation;
        }

        private static int ResolveSubmeshIndex(SpsTugInstance inst, Mesh mesh, int materialCount)
        {
            var upperSubmesh = Mathf.Max(0, mesh != null ? mesh.subMeshCount - 1 : 0);
            var upperMaterial = Mathf.Max(0, materialCount - 1);
            var upper = Mathf.Min(upperSubmesh, upperMaterial);
            return Mathf.Clamp(inst.SubmeshIndex, 0, upper);
        }

        private static void SaveAssetBestEffort(nadena.dev.ndmf.BuildContext ctx, UnityEngine.Object asset)
        {
            if (ctx == null || asset == null) return;
            try
            {
                ctx.AssetSaver?.SaveAsset(asset);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"{LogPrefix} 资产持久化失败（{asset.name}）：{e.Message}");
            }
        }
    }
}
