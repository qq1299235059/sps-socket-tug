using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using Vrc.SpsSocketTug;
using Vrc.SpsSocketTug.Editor.UI;

namespace Vrc.SpsSocketTug.Editor.Tools
{
    /// <summary>
    /// 便携式模型预设导出 / 导入工具（.spstug 单文件格式）：
    /// 将组件的全部可移植参数（手感曲线、联动形态键、总开关与 Plug 粗细轮盘、变形模式设置）
    /// 以及无损 PNG 遮罩贴图打包为单个 UTF-8 JSON 文件，便于直接向其他创作者或买家分发模型预设。
    /// 导入时自动将内嵌遮罩解包至 Assets/SpsTugPresets/ 并配置为线性/无压缩/无 Mipmap，
    /// 同时保留目标角色自身的 Socket 与 Target Mesh 引用，全程支持 Ctrl+Z 撤销。
    /// </summary>
    internal static class SpsTugPresetUtil
    {
        internal const string FileExtension = "spstug";
        internal const string DefaultMaskExtractFolder = "Assets/SpsTugPresets";
        private const int CurrentFormatVersion = 1;

        [Serializable]
        internal sealed class PresetExtraBlendShapeDto
        {
            public string rendererNameHint = string.Empty;
            public string blendShapeName = string.Empty;
            public float targetWeight = 100f;
            public bool holdDuringSnapBack;
            public bool scaleWithPull = true;
            public float triggerPullDistance;
            public float fullPullDistance = 0.030f;
        }

        [Serializable]
        internal sealed class PresetTessellationDto
        {
            public float maxTessellationFactor = 12.0f;
            public float phongSmoothing = 0.35f;
            public int buildTimeSubdivLevels;
            public bool autoDetectSubmeshIndex = true;
            public int manualSubmeshIndex;
            public bool syncOutlinePass = true;
            public bool syncShadowCasterPass = true;
        }

        [Serializable]
        internal sealed class PresetBlendShapesDto
        {
            public bool enableSystemToggle = true;
            public string systemToggleParameter = "SPS_Tug_Enable";
            public bool systemToggleDefaultOn = true;
            public string menuFolderName = "SPS 拉扯";

            public bool enablePreTugBlendShape;
            public string preTugBlendShapeName = string.Empty;
            public float preTugTargetWeight = 100f;
            public float preTugLeadDepth = -0.020f;
            public float preTugBlendDuration = 0.12f;

            public bool enableWrapWheel;
            public string wrapWheelParameter = "SPS_Tug_PlugFit";
            public float wrapWheelDefaultValue = 0.5f;
            public float wrapWheelMaxWeight = 100f;
            public bool plugFitScalePull = true;
            public float plugFitMinPullScale = 0.35f;

            public bool enableManualPullWheel;
            public string manualPullWheelParameter = "SPS_Tug_ManualPull";
            public string manualPullResetParameter = string.Empty;

            public List<PresetExtraBlendShapeDto> extraBlendShapes = new List<PresetExtraBlendShapeDto>();
        }

        [Serializable]
        internal sealed class PresetFileDto
        {
            public int formatVersion = CurrentFormatVersion;
            public string presetName = string.Empty;
            public string exportedAtUtc = string.Empty;
            public string avatarNameHint = string.Empty;
            public string socketNameHint = string.Empty;
            public string meshNameHint = string.Empty;

            public SpsTugBackendMode backendMode = SpsTugBackendMode.Auto;
            public SpsTugMaskChannelMode maskChannelMode = SpsTugMaskChannelMode.SingleChannelAutoDerive;

            public SpsTugGeometrySettings geometry = new SpsTugGeometrySettings();
            public SpsTugDynamicsSettings dynamics = new SpsTugDynamicsSettings();
            public PresetTessellationDto tessellation = new PresetTessellationDto();
            public SpsTugPhysBoneSettings physBone = new SpsTugPhysBoneSettings();
            public PresetBlendShapesDto blendShapes = new PresetBlendShapesDto();

            public bool hasEmbeddedMask;
            public string maskFileName = string.Empty;
            public int maskWidth;
            public int maskHeight;
            public string maskPngBase64 = string.Empty;
        }

        // ==================================================================
        // 交互入口（对话框）
        // ==================================================================

        internal static void ExportWithDialog(SpsSocketTugComponent comp)
        {
            if (comp == null)
            {
                EditorUtility.DisplayDialog(SpsTugUiUtil.DisplayName, "请先选择一个挂有 SPS Socket Tug 组件的物体。", "好");
                return;
            }

            var defaultName = BuildDefaultPresetName(comp);
            var savePath = EditorUtility.SaveFilePanel(
                "导出 SPS Socket Tug 预设（含遮罩与全部参数）",
                Application.dataPath,
                defaultName,
                FileExtension);
            if (string.IsNullOrEmpty(savePath)) return;

            var ok = ExportToFile(comp, savePath, out var summary);
            EditorUtility.DisplayDialog(SpsTugUiUtil.DisplayName, summary, ok ? "好" : "知道了");
        }

        internal static bool ImportWithDialog(SpsSocketTugComponent[] targets, out string summary)
        {
            summary = string.Empty;
            if (targets == null || targets.Length == 0 || targets[0] == null)
            {
                summary = "请先选择一个挂有 SPS Socket Tug 组件的物体。";
                EditorUtility.DisplayDialog(SpsTugUiUtil.DisplayName, summary, "好");
                return false;
            }

            var openPath = EditorUtility.OpenFilePanel(
                "导入 SPS Socket Tug 预设 (.spstug)",
                Application.dataPath,
                FileExtension);
            if (string.IsNullOrEmpty(openPath)) return false;

            var ok = ImportFromFile(targets, openPath, DefaultMaskExtractFolder, out summary);
            EditorUtility.DisplayDialog(SpsTugUiUtil.DisplayName, summary, ok ? "好" : "知道了");
            return ok;
        }

        // ==================================================================
        // 核心导出 / 导入（纯 API，可供自动化测试直接调用）
        // ==================================================================

        internal static bool ExportToFile(SpsSocketTugComponent comp, string filePath, out string summary)
        {
            summary = string.Empty;
            if (comp == null)
            {
                summary = "组件为空，无法导出。";
                return false;
            }

            if (string.IsNullOrWhiteSpace(filePath))
            {
                summary = "输出文件路径为空。";
                return false;
            }

            try
            {
                var dto = CapturePreset(comp, Path.GetFileNameWithoutExtension(filePath));
                var dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var json = JsonUtility.ToJson(dto, true);
                File.WriteAllText(filePath, json, new UTF8Encoding(false));

                var sizeKb = new FileInfo(filePath).Length / 1024f;
                var maskInfo = dto.hasEmbeddedMask
                    ? $"已内嵌无损遮罩 PNG（{dto.maskWidth}×{dto.maskHeight}）"
                    : "未包含遮罩贴图（组件当前未指定遮罩）";

                summary = $"预设导出成功！\n• 文件：{filePath}（{sizeKb:F1} KB）\n• 遮罩：{maskInfo}\n• 联动形态键：{dto.blendShapes.extraBlendShapes.Count} 条";
                Debug.Log("[SPS Socket Tug] " + summary.Replace('\n', ' '));
                return true;
            }
            catch (Exception e)
            {
                summary = "导出预设失败：" + e.Message;
                Debug.LogError("[SPS Socket Tug] " + summary + "\n" + e);
                return false;
            }
        }

        internal static bool ImportFromFile(
            SpsSocketTugComponent[] targets,
            string filePath,
            string maskExtractFolder,
            out string summary)
        {
            summary = string.Empty;
            if (targets == null || targets.Length == 0)
            {
                summary = "没有可导入的目标组件。";
                return false;
            }

            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                summary = "找不到预设文件：" + filePath;
                return false;
            }

            try
            {
                var json = File.ReadAllText(filePath, Encoding.UTF8);
                var dto = JsonUtility.FromJson<PresetFileDto>(json);
                if (dto == null || dto.formatVersion <= 0)
                {
                    summary = "预设文件格式无效或已损坏。";
                    return false;
                }

                // 兼容 v1.0.0 旧预设文件（尚未包含 snapReleaseDepth 字段时自动沿用 maxPullDistance）
                if (dto.geometry != null && json.IndexOf("\"snapReleaseDepth\"", StringComparison.Ordinal) < 0)
                {
                    dto.geometry.snapReleaseDepth = dto.geometry.maxPullDistance;
                }

                if (dto.formatVersion > CurrentFormatVersion)
                {
                    summary = $"该预设版本（v{dto.formatVersion}）高于当前插件支持的版本（v{CurrentFormatVersion}），请先升级插件。";
                    return false;
                }

                Texture2D extractedMask = null;
                string extractedAssetPath = null;
                if (dto.hasEmbeddedMask && !string.IsNullOrEmpty(dto.maskPngBase64))
                {
                    var pngBytes = Convert.FromBase64String(dto.maskPngBase64);
                    var presetTag = SanitizeFileName(string.IsNullOrEmpty(dto.presetName)
                        ? Path.GetFileNameWithoutExtension(filePath)
                        : dto.presetName);
                    var folder = string.IsNullOrWhiteSpace(maskExtractFolder)
                        ? DefaultMaskExtractFolder
                        : maskExtractFolder.Replace('\\', '/').TrimEnd('/');

                    extractedMask = ExtractAndImportMask(pngBytes, folder, presetTag, out extractedAssetPath);
                }

                Undo.IncrementCurrentGroup();
                Undo.SetCurrentGroupName("导入 SPS Socket Tug 预设");

                var missingShapes = new List<string>();
                var appliedCount = 0;

                foreach (var comp in targets)
                {
                    if (comp == null) continue;
                    Undo.RecordObject(comp, "导入 SPS Socket Tug 预设");
                    ApplyPresetToComponent(comp, dto, extractedMask, missingShapes);
                    EditorUtility.SetDirty(comp);
                    appliedCount++;
                }

                var sb = new StringBuilder();
                sb.AppendLine($"预设「{(string.IsNullOrEmpty(dto.presetName) ? Path.GetFileNameWithoutExtension(filePath) : dto.presetName)}」已成功导入（应用到 {appliedCount} 个组件）！");
                if (extractedMask != null)
                {
                    sb.AppendLine($"• 遮罩已解包并自动优化为线性无压缩：{extractedAssetPath}");
                }
                else
                {
                    sb.AppendLine("• 该预设未附带遮罩贴图，已保留组件原有遮罩。");
                }

                if (missingShapes.Count > 0)
                {
                    sb.AppendLine($"• 提示：当前网格缺少以下形态键（已保留名称供核对）：{string.Join("、", missingShapes)}");
                }

                summary = sb.ToString().TrimEnd();
                Debug.Log("[SPS Socket Tug] " + summary.Replace('\n', ' '));
                return true;
            }
            catch (Exception e)
            {
                summary = "导入预设失败：" + e.Message;
                Debug.LogError("[SPS Socket Tug] " + summary + "\n" + e);
                return false;
            }
        }

        // ==================================================================
        // 序列化捕获与还原
        // ==================================================================

        private static PresetFileDto CapturePreset(SpsSocketTugComponent comp, string presetName)
        {
            var avatarRoot = SpsTugUiUtil.FindAvatarRoot(comp.gameObject);
            var dto = new PresetFileDto
            {
                formatVersion = CurrentFormatVersion,
                presetName = string.IsNullOrWhiteSpace(presetName) ? BuildDefaultPresetName(comp) : presetName.Trim(),
                exportedAtUtc = DateTime.UtcNow.ToString("O"),
                avatarNameHint = avatarRoot != null ? avatarRoot.name : string.Empty,
                socketNameHint = comp.targetSpsSocket != null ? comp.targetSpsSocket.name : string.Empty,
                meshNameHint = comp.targetMesh != null ? comp.targetMesh.name : string.Empty,
                backendMode = comp.backendMode,
                maskChannelMode = comp.maskChannelMode,
                geometry = CloneViaJson(comp.geometry ?? new SpsTugGeometrySettings()),
                dynamics = CloneViaJson(comp.dynamics ?? new SpsTugDynamicsSettings()),
                physBone = CloneViaJson(comp.physBone ?? new SpsTugPhysBoneSettings())
            };

            var tess = comp.tessellation ?? new SpsTugTessellationSettings();
            dto.tessellation = new PresetTessellationDto
            {
                maxTessellationFactor = tess.maxTessellationFactor,
                phongSmoothing = tess.phongSmoothing,
                buildTimeSubdivLevels = tess.buildTimeSubdivLevels,
                autoDetectSubmeshIndex = tess.autoDetectSubmeshIndex,
                manualSubmeshIndex = tess.manualSubmeshIndex,
                syncOutlinePass = tess.syncOutlinePass,
                syncShadowCasterPass = tess.syncShadowCasterPass
            };

            var bs = comp.blendShapes ?? new SpsTugBlendShapeSettings();
            var bsDto = new PresetBlendShapesDto
            {
                enableSystemToggle = bs.enableSystemToggle,
                systemToggleParameter = bs.systemToggleParameter ?? "SPS_Tug_Enable",
                systemToggleDefaultOn = bs.systemToggleDefaultOn,
                menuFolderName = bs.menuFolderName ?? "SPS 拉扯",
                enablePreTugBlendShape = bs.enablePreTugBlendShape,
                preTugBlendShapeName = bs.preTugBlendShapeName ?? string.Empty,
                preTugTargetWeight = bs.preTugTargetWeight,
                preTugLeadDepth = bs.preTugLeadDepth,
                preTugBlendDuration = bs.preTugBlendDuration,
                enableWrapWheel = bs.enableWrapWheel,
                wrapWheelParameter = bs.wrapWheelParameter ?? "SPS_Tug_PlugFit",
                wrapWheelDefaultValue = bs.wrapWheelDefaultValue,
                wrapWheelMaxWeight = bs.wrapWheelMaxWeight,
                plugFitScalePull = bs.plugFitScalePull,
                plugFitMinPullScale = bs.plugFitMinPullScale,
                enableManualPullWheel = bs.enableManualPullWheel,
                manualPullWheelParameter = bs.manualPullWheelParameter ?? "SPS_Tug_ManualPull",
                manualPullResetParameter = bs.manualPullResetParameter ?? string.Empty
            };

            if (bs.extraBlendShapes != null)
            {
                for (var i = 0; i < bs.extraBlendShapes.Count; i++)
                {
                    var e = bs.extraBlendShapes[i];
                    if (e == null) continue;
                    bsDto.extraBlendShapes.Add(new PresetExtraBlendShapeDto
                    {
                        rendererNameHint = e.renderer != null && e.renderer != comp.targetMesh ? e.renderer.name : string.Empty,
                        blendShapeName = e.blendShapeName ?? string.Empty,
                        targetWeight = e.targetWeight,
                        holdDuringSnapBack = e.holdDuringSnapBack,
                        scaleWithPull = e.scaleWithPull,
                        triggerPullDistance = e.triggerPullDistance,
                        fullPullDistance = e.fullPullDistance
                    });
                }
            }

            dto.blendShapes = bsDto;

            if (comp.stretchMask != null && TryEncodeMaskPng(comp.stretchMask, out var pngBytes, out var w, out var h))
            {
                dto.hasEmbeddedMask = true;
                dto.maskFileName = SanitizeFileName(comp.stretchMask.name) + ".png";
                dto.maskWidth = w;
                dto.maskHeight = h;
                dto.maskPngBase64 = Convert.ToBase64String(pngBytes);
            }

            return dto;
        }

        private static void ApplyPresetToComponent(
            SpsSocketTugComponent comp,
            PresetFileDto dto,
            Texture2D extractedMask,
            List<string> missingShapes)
        {
            comp.backendMode = dto.backendMode;
            comp.maskChannelMode = dto.maskChannelMode;

            if (extractedMask != null)
            {
                comp.stretchMask = extractedMask;
            }

            if (dto.geometry != null)
            {
                comp.geometry = CloneViaJson(dto.geometry);
            }

            if (dto.dynamics != null)
            {
                comp.dynamics = CloneViaJson(dto.dynamics);
            }

            if (dto.physBone != null)
            {
                comp.physBone = CloneViaJson(dto.physBone);
            }

            if (dto.tessellation != null)
            {
                if (comp.tessellation == null) comp.tessellation = new SpsTugTessellationSettings();
                comp.tessellation.maxTessellationFactor = dto.tessellation.maxTessellationFactor;
                comp.tessellation.phongSmoothing = dto.tessellation.phongSmoothing;
                comp.tessellation.buildTimeSubdivLevels = dto.tessellation.buildTimeSubdivLevels;
                comp.tessellation.autoDetectSubmeshIndex = dto.tessellation.autoDetectSubmeshIndex;
                comp.tessellation.manualSubmeshIndex = dto.tessellation.manualSubmeshIndex;
                comp.tessellation.syncOutlinePass = dto.tessellation.syncOutlinePass;
                comp.tessellation.syncShadowCasterPass = dto.tessellation.syncShadowCasterPass;
                // 保留目标角色本地的 preSubdividedOriginalMesh / preSubdividedMeshAsset 不被覆盖
            }

            if (dto.blendShapes != null)
            {
                if (comp.blendShapes == null) comp.blendShapes = new SpsTugBlendShapeSettings();
                var bs = comp.blendShapes;
                var src = dto.blendShapes;

                bs.enableSystemToggle = src.enableSystemToggle;
                bs.systemToggleParameter = src.systemToggleParameter ?? "SPS_Tug_Enable";
                bs.systemToggleDefaultOn = src.systemToggleDefaultOn;
                bs.menuFolderName = src.menuFolderName ?? "SPS 拉扯";

                bs.enablePreTugBlendShape = src.enablePreTugBlendShape;
                bs.preTugBlendShapeName = src.preTugBlendShapeName ?? string.Empty;
                bs.preTugTargetWeight = src.preTugTargetWeight;
                bs.preTugLeadDepth = src.preTugLeadDepth;
                bs.preTugBlendDuration = src.preTugBlendDuration;

                bs.enableWrapWheel = src.enableWrapWheel;
                bs.wrapWheelParameter = src.wrapWheelParameter ?? "SPS_Tug_PlugFit";
                bs.wrapWheelDefaultValue = src.wrapWheelDefaultValue;
                bs.wrapWheelMaxWeight = src.wrapWheelMaxWeight;
                bs.plugFitScalePull = src.plugFitScalePull;
                bs.plugFitMinPullScale = src.plugFitMinPullScale;
                bs.enableManualPullWheel = src.enableManualPullWheel;
                bs.manualPullWheelParameter = string.IsNullOrEmpty(src.manualPullWheelParameter) ? "SPS_Tug_ManualPull" : src.manualPullWheelParameter;
                bs.manualPullResetParameter = src.manualPullResetParameter ?? string.Empty;
                // 保留目标角色本地的 menuInstallTarget 引用

                var avatarRoot = SpsTugUiUtil.FindAvatarRoot(comp.gameObject);
                var mainMesh = comp.targetMesh != null ? comp.targetMesh.sharedMesh : null;

                if (!string.IsNullOrEmpty(bs.preTugBlendShapeName) && mainMesh != null &&
                    mainMesh.GetBlendShapeIndex(bs.preTugBlendShapeName) < 0 &&
                    !missingShapes.Contains(bs.preTugBlendShapeName))
                {
                    missingShapes.Add(bs.preTugBlendShapeName);
                }

                bs.extraBlendShapes = new List<SpsTugExtraBlendShape>();
                if (src.extraBlendShapes != null)
                {
                    for (var i = 0; i < src.extraBlendShapes.Count; i++)
                    {
                        var e = src.extraBlendShapes[i];
                        if (e == null) continue;

                        SkinnedMeshRenderer resolvedSmr = null;
                        if (!string.IsNullOrEmpty(e.rendererNameHint) && avatarRoot != null)
                        {
                            foreach (var smr in avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                            {
                                if (smr != null && string.Equals(smr.name, e.rendererNameHint, StringComparison.OrdinalIgnoreCase))
                                {
                                    resolvedSmr = smr;
                                    break;
                                }
                            }
                        }

                        var checkMesh = resolvedSmr != null ? resolvedSmr.sharedMesh : mainMesh;
                        if (!string.IsNullOrEmpty(e.blendShapeName) && checkMesh != null &&
                            checkMesh.GetBlendShapeIndex(e.blendShapeName) < 0 &&
                            !missingShapes.Contains(e.blendShapeName))
                        {
                            missingShapes.Add(e.blendShapeName);
                        }

                        bs.extraBlendShapes.Add(new SpsTugExtraBlendShape
                        {
                            renderer = resolvedSmr,
                            blendShapeName = e.blendShapeName ?? string.Empty,
                            targetWeight = e.targetWeight,
                            holdDuringSnapBack = e.holdDuringSnapBack,
                            scaleWithPull = e.scaleWithPull,
                            triggerPullDistance = e.triggerPullDistance,
                            fullPullDistance = e.fullPullDistance
                        });
                    }
                }
            }
        }

        // ==================================================================
        // 无损遮罩 PNG 编码与解包导入
        // ==================================================================

        private static bool TryEncodeMaskPng(Texture2D texture, out byte[] pngBytes, out int width, out int height)
        {
            pngBytes = null;
            width = 0;
            height = 0;
            if (texture == null) return false;

            width = texture.width;
            height = texture.height;

            // 1) 若磁盘上是原始 PNG 文件，直接读取原文件字节（100% 逐字节无损，不受压缩导入设置影响）
            var assetPath = AssetDatabase.GetAssetPath(texture);
            if (!string.IsNullOrEmpty(assetPath) &&
                assetPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(assetPath))
            {
                pngBytes = File.ReadAllBytes(assetPath);
                return pngBytes != null && pngBytes.Length > 0;
            }

            // 2) 若贴图本身可读，直接 EncodeToPNG
            if (texture.isReadable)
            {
                try
                {
                    pngBytes = texture.EncodeToPNG();
                    if (pngBytes != null && pngBytes.Length > 0) return true;
                }
                catch (Exception)
                {
                    // 继续走 RenderTexture 兜底
                }
            }

            // 3) 兜底：通过线性 RenderTexture 无损回读并编码为 PNG
            var prev = RenderTexture.active;
            RenderTexture rt = null;
            Texture2D readable = null;
            try
            {
                rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                Graphics.Blit(texture, rt);
                RenderTexture.active = rt;

                readable = new Texture2D(width, height, TextureFormat.RGBA32, false, true);
                readable.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                readable.Apply(false, false);

                pngBytes = readable.EncodeToPNG();
                return pngBytes != null && pngBytes.Length > 0;
            }
            finally
            {
                RenderTexture.active = prev;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (readable != null) UnityEngine.Object.DestroyImmediate(readable);
            }
        }

        private static Texture2D ExtractAndImportMask(byte[] pngBytes, string folder, string presetTag, out string assetPath)
        {
            if (!Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
            }

            assetPath = $"{folder}/{presetTag}_Mask.png";
            File.WriteAllBytes(assetPath, pngBytes);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);

            var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (importer != null)
            {
                importer.sRGBTexture = false;
                importer.mipmapEnabled = false;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.isReadable = true;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.npotScale = TextureImporterNPOTScale.None;
                importer.SaveAndReimport();
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        }

        private static T CloneViaJson<T>(T value) where T : new()
        {
            if (value == null) return new T();
            return JsonUtility.FromJson<T>(JsonUtility.ToJson(value));
        }

        private static string BuildDefaultPresetName(SpsSocketTugComponent comp)
        {
            var avatarRoot = SpsTugUiUtil.FindAvatarRoot(comp.gameObject);
            var avatarPart = avatarRoot != null ? SanitizeFileName(avatarRoot.name) : "Avatar";
            var sockPart = comp.targetSpsSocket != null ? SanitizeFileName(comp.targetSpsSocket.name) : SanitizeFileName(comp.gameObject.name);
            return $"{avatarPart}_{sockPart}_Preset";
        }

        private static string SanitizeFileName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "SpsTugPreset";
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(raw.Length);
            for (var i = 0; i < raw.Length; i++)
            {
                var ch = raw[i];
                var bad = false;
                for (var k = 0; k < invalid.Length; k++)
                {
                    if (ch == invalid[k]) { bad = true; break; }
                }
                sb.Append(bad ? '_' : ch);
            }
            return sb.ToString().Trim();
        }
    }
}
