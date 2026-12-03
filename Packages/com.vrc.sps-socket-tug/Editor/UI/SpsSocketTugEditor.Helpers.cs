using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using VRC.SDK3.Avatars.ScriptableObjects;
using Vrc.SpsSocketTug;
using Vrc.SpsSocketTug.Editor.Backends.PathA;
using Vrc.SpsSocketTug.Editor.Core;
using Vrc.SpsSocketTug.Editor.Plugin;
using Vrc.SpsSocketTug.Editor.Tools;


namespace Vrc.SpsSocketTug.Editor.UI
{
    public sealed partial class SpsSocketTugEditor
    {
        // ==================================================================
        // 后端描述与导入检测
        // ==================================================================

        private static SpsTugBackendMode ResolveEffectiveBackend(SpsSocketTugComponent comp, out string hint)
        {
            var family = DetectShaderFamily(comp.targetMesh);
            var famLabel = string.IsNullOrEmpty(family) ? T("未知/第三方", "その他", "Third-Party", "기타 셰이더") : family;

            switch (comp.backendMode)
            {
                case SpsTugBackendMode.BuildTimeSubdivBlendShape:
                    hint = T(
                        $"当前：形态键变形 · 零材质改动，兼容 {famLabel}。",
                        $"現在：シェイプキー変形 · マテリアル非改変（{famLabel} 互換）。",
                        $"Active: BlendShape · Zero material changes, compatible with {famLabel}.",
                        $"현재: 블렌드셰이프 변형 · 머티리얼 무변경 ({famLabel} 호환).");
                    return SpsTugBackendMode.BuildTimeSubdivBlendShape;

                case SpsTugBackendMode.GpuShaderTessellation:
                    if (family == "lilToon")
                        hint = LilToonTessShaderGenerator.IsAvailable
                            ? T("✓ 已识别 lilToon：将自动生成同源 GPU 曲面细分着色器，光照与描边完全一致。",
                                "✓ lilToon 検出：同源 GPU 細分化シェーダーを自動生成します。",
                                "✓ lilToon detected: will generate same-source GPU tessellation shader.",
                                "✓ lilToon 감지: 동원 GPU 세분화 셰이더를 자동 생성합니다.")
                            : T("⚠ lilToon 缺少细分变体，建议改用「形态键变形」。",
                                "⚠ lilToon 細分化バリアントが見つかりません。シェイプキー変形を推奨します。",
                                "⚠ lilToon tessellation variant missing; BlendShape mode recommended.",
                                "⚠ lilToon 세분화 변형이 없습니다. 블렌드셰이프 모드를 권장합니다.");
                    else if (family == "Poiyomi")
                        hint = PoiyomiTessShaderGenerator.IsTemplateReady
                            ? T("✓ 已识别 Poiyomi：将自动生成同源 GPU 曲面细分着色器（兼容锁定/解锁材质）。",
                                "✓ Poiyomi 検出：同源 GPU 細分化シェーダーを自動生成します（Locked/Unlocked 両対応）。",
                                "✓ Poiyomi detected: will generate same-source GPU tessellation shader (Locked & Unlocked).",
                                "✓ Poiyomi 감지: 동원 GPU 세분화 셰이더를 자동 생성합니다 (잠금/해제 모두 호환).")
                            : T("⚠ 缺少 Poiyomi 细分模板，建议改用「形态键变形」。",
                                "⚠ Poiyomi テンプレートが見つかりません。シェイプキー変形を推奨します。",
                                "⚠ Poiyomi template missing; BlendShape mode recommended.",
                                "⚠ Poiyomi 템플릿이 없습니다. 블렌드셰이프 모드를 권장합니다.");
                    else if (family == "Unity Built-in")
                        hint = T("✓ 已识别 Unity 内置材质：将使用独立 GPU 曲面细分着色器。",
                                 "✓ Unity 標準マテリアル検出：独立 GPU 細分化シェーダーを使用します。",
                                 "✓ Unity Built-in shader detected: will use standalone GPU tessellation.",
                                 "✓ Unity 기본 셰이더 감지: 독립 GPU 세분화 셰이더를 사용합니다.");
                    else
                        hint = T("⚠ 第三方着色器强开 GPU 细分外观为近似还原；如有色差请切回「形态键变形」。",
                                 "⚠ 他社シェーダーでの GPU 細分化は近似描画です。色差が出る場合はシェイプキー変形に戻してください。",
                                 "⚠ Forced GPU tessellation on third-party shader uses approximate shading; switch to BlendShape if color shifts.",
                                 "⚠ 타사 셰이더에 GPU 세분화 강제 적용 시 근사 렌더링됩니다. 색 차이가 있으면 블렌드셰이프로 전환하세요.");
                    return SpsTugBackendMode.GpuShaderTessellation;

                case SpsTugBackendMode.ProceduralBonePhysBone:
                    hint = T(
                        "当前：动骨物理回弹 · 生成程序化骨骼与 PhysBone，不改动材质。",
                        "現在：PhysBone 物理揺れ · プロシージャルボーン＋PhysBone 生成（マテリアル非改変）。",
                        "Active: Procedural PhysBone · Generates procedural bone + PhysBone, zero material changes.",
                        "현재: PhysBone 물리 반동 · 프로시저럴 본 및 PhysBone 생성 (머티리얼 무변경).");
                    return SpsTugBackendMode.ProceduralBonePhysBone;

                case SpsTugBackendMode.AutoAggressive:
                    if (family == "lilToon" && LilToonTessShaderGenerator.IsAvailable)
                    {
                        hint = T("✓ 自动优先 GPU：已识别 lilToon，将启用同源 GPU 细分（失败自动回退形态键）。",
                                 "✓ GPU優先：lilToon 同源 GPU 細分化を使用します（失敗時は自動フォールバック）。",
                                 "✓ Prefer GPU: using same-source lilToon GPU tessellation (safe fallback).",
                                 "✓ GPU 우선: lilToon 동원 GPU 세분화 사용 (실패 시 자동 폴백).");
                        return SpsTugBackendMode.GpuShaderTessellation;
                    }
                    if (family == "Poiyomi" && PoiyomiTessShaderGenerator.IsTemplateReady)
                    {
                        hint = T("✓ 自动优先 GPU：已识别 Poiyomi，将启用同源 GPU 细分（失败自动回退形态键）。",
                                 "✓ GPU優先：Poiyomi 同源 GPU 細分化を使用します（失敗時は自動フォールバック）。",
                                 "✓ Prefer GPU: using same-source Poiyomi GPU tessellation (safe fallback).",
                                 "✓ GPU 우선: Poiyomi 동원 GPU 세분화 사용 (실패 시 자동 폴백).");
                        return SpsTugBackendMode.GpuShaderTessellation;
                    }
                    if (family == "Unity Built-in")
                    {
                        hint = T("✓ 自动优先 GPU：已识别内置材质，将启用 GPU 曲面细分。",
                                 "✓ GPU優先：標準マテリアルに GPU 細分化を使用します。",
                                 "✓ Prefer GPU: using GPU tessellation on built-in material.",
                                 "✓ GPU 우선: 기본 머티리얼에 GPU 세분화를 사용합니다.");
                        return SpsTugBackendMode.GpuShaderTessellation;
                    }
                    hint = T($"当前材质为 {famLabel}，将安全回退至「形态键变形」。",
                             $"現在のマテリアル（{famLabel}）のため「シェイプキー変形」へ安全にフォールバックします。",
                             $"Using BlendShape safely for {famLabel}.",
                             $"현재 머티리얼({famLabel})이므로 블렌드셰이프 변형으로 안전하게 폴백합니다.");
                    return SpsTugBackendMode.BuildTimeSubdivBlendShape;

                default: // Auto
                    if (family == "Unity Built-in")
                    {
                        hint = T("自动选择：已识别内置材质，将启用「GPU 实时细分」。",
                                 "自動選択：標準マテリアルを検出、「GPU 細分化」を使用します。",
                                 "Auto: Unity Built-in detected, using GPU Tessellation.",
                                 "자동 선택: 기본 머티리얼 감지, GPU 세분화를 사용합니다.");
                        return SpsTugBackendMode.GpuShaderTessellation;
                    }
                    hint = string.IsNullOrEmpty(family)
                        ? T("自动选择：将采用零材质风险的「形态键变形」。",
                            "自動選択：マテリアル非改変の「シェイプキー変形」を使用します。",
                            "Auto: using shader-safe BlendShape mode.",
                            "자동 선택: 머티리얼 무변경 블렌드셰이프 변형을 사용합니다.")
                        : T($"自动选择：已识别 {family}，默认走零材质改动的「形态键变形」（可勾选上方优先 GPU）。",
                            $"自動選択：{family} 検出、標準では「シェイプキー変形」を使用（上で GPU 優先に変更可）。",
                            $"Auto: {family} detected, using shader-safe BlendShape (check above to prefer GPU).",
                            $"자동 선택: {family} 감지, 기본 블렌드셰이프 변형 사용 (위에서 GPU 우선 선택 가능).");
                    return SpsTugBackendMode.BuildTimeSubdivBlendShape;
            }
        }

        private static string DescribeActiveEngineSummary(SpsSocketTugComponent comp)
        {
            var effective = ResolveEffectiveBackend(comp, out _);
            var family = DetectShaderFamily(comp.targetMesh);
            var famText = string.IsNullOrEmpty(family) ? string.Empty : $" · {family}";
            var prefix = T("引擎：", "エンジン：", "Engine: ", "엔진: ");

            switch (effective)
            {
                case SpsTugBackendMode.GpuShaderTessellation:
                    return prefix + T("GPU 实时细分", "GPU 細分化", "GPU Tessellation", "GPU 세분화") + famText;
                case SpsTugBackendMode.ProceduralBonePhysBone:
                    return prefix + T("动骨物理回弹", "PhysBone 物理", "PhysBone", "PhysBone 물리") + famText;
                default:
                    return prefix + T("形态键变形", "シェイプキー", "BlendShape", "블렌드셰이프") + famText;
            }
        }

        private static string DetectShaderFamily(SkinnedMeshRenderer renderer)
        {
            if (renderer == null || renderer.sharedMaterials == null) return null;
            foreach (var mat in renderer.sharedMaterials)
            {
                if (mat == null || mat.shader == null) continue;
                if (SpsTugShaderLibrary.IsLilToon(mat.shader)) return "lilToon";
                if (SpsTugShaderLibrary.IsPoiyomi(mat.shader)) return "Poiyomi";
                if (SpsTugShaderLibrary.IsUnityBuiltin(mat.shader)) return "Unity Built-in";
            }
            return null;
        }

        private static bool TryInspectMaskImport(Texture2D texture, out bool sRgb, out bool compressed, out bool mipmap)
        {
            sRgb = compressed = mipmap = false;
            if (texture == null) return false;
            var assetPath = AssetDatabase.GetAssetPath(texture);
            if (string.IsNullOrEmpty(assetPath)) return false;
            var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (importer == null) return false;

            sRgb = importer.sRGBTexture;
            compressed = importer.textureCompression != TextureImporterCompression.Uncompressed;
            mipmap = importer.mipmapEnabled;
            return true;
        }
    }
}
