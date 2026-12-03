using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using Vrc.SpsSocketTug;
using Vrc.SpsSocketTug.Editor.Backends.PathB;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.Tools
{
    /// <summary>
    /// 手动提前预细分网格工具：
    /// 供「形态键变形」与「动骨物理回弹」模式在编辑期一次性生成遮罩过渡带的红绿共形细分网格资产，
    /// 完整保留全部原生形态键、蒙皮权重与原始平滑法线，彻底消除上传/Play Mode 构建期的重复细分耗时。
    /// 支持一键还原原始 FBX 网格。
    /// </summary>
    internal static class SpsTugPreSubdivideUtil
    {
        private const string OutputFolder = "Assets/SpsTugPreSubdivMeshes";

        internal static bool PreSubdivideAndSave(SpsSocketTugComponent comp, int levels, out string summary)
        {
            summary = string.Empty;
            if (comp == null || comp.targetMesh == null)
            {
                summary = "请先指定目标皮肤网格（Target Mesh）。";
                return false;
            }

            if (comp.stretchMask == null)
            {
                summary = "请先指定拉扯区域遮罩（Stretch Mask），细分器需要按遮罩范围局部加密。";
                return false;
            }

            var smr = comp.targetMesh;
            var tess = comp.tessellation ?? (comp.tessellation = new SpsTugTessellationSettings());

            // 始终以未细分前的原始网格作为源，避免重复点击叠加细分
            var sourceMesh = tess.preSubdividedOriginalMesh != null && tess.preSubdividedMeshAsset == smr.sharedMesh
                ? tess.preSubdividedOriginalMesh
                : smr.sharedMesh;

            if (sourceMesh == null)
            {
                summary = "目标渲染器上没有有效网格。";
                return false;
            }

            if (!SpsTugMeshUtil.IsReadable(sourceMesh))
            {
                summary = $"网格「{sourceMesh.name}」未开启 Read/Write Enabled，请先点击顶部一键开启按钮。";
                return false;
            }

            levels = Mathf.Clamp(levels, 1, 3);
            var origVerts = sourceMesh.vertexCount;
            var origShapes = sourceMesh.blendShapeCount;

            try
            {
                EditorUtility.DisplayProgressBar("SPS Socket Tug 预细分", $"正在读取遮罩并执行 {levels} 阶无裂缝局部细分...", 0.25f);

                var mask = SpsTugMask.Load(comp.stretchMask, comp.maskChannelMode);
                if (!mask.HasActiveArea)
                {
                    summary = "遮罩全黑，未检测到需要细分的区域。";
                    return false;
                }

                var subFilter = -1;
                if (sourceMesh.subMeshCount > 1)
                {
                    subFilter = tess.autoDetectSubmeshIndex
                        ? SpsTugMeshUtil.FindActiveSubmesh(sourceMesh, mask, tess.manualSubmeshIndex)
                        : Mathf.Clamp(tess.manualSubmeshIndex, 0, sourceMesh.subMeshCount - 1);
                }

                var clone = SpsTugMeshUtil.Clone(sourceMesh, $"_SubdivL{levels}");
                EditorUtility.DisplayProgressBar("SPS Socket Tug 预细分",
                    $"正在对 {origVerts:N0} 顶点 / {origShapes} 形态键执行共形细分（请稍候）...", 0.55f);

                var subdivided = ConformalMeshSubdivider.Subdivide(clone, mask, levels, subFilter);
                if (subdivided == null || subdivided.vertexCount <= origVerts)
                {
                    if (clone != null) UnityEngine.Object.DestroyImmediate(clone);
                    summary = "细分未产生新增顶点（请检查遮罩是否在目标材质槽的 UV0 范围内）。";
                    return false;
                }

                EditorUtility.DisplayProgressBar("SPS Socket Tug 预细分", "正在保存预细分网格资产...", 0.85f);

                if (!Directory.Exists(OutputFolder))
                {
                    Directory.CreateDirectory(OutputFolder);
                }

                var avatarRoot = UI.SpsTugUiUtil.FindAvatarRoot(comp.gameObject);
                var prefix = Sanitize(avatarRoot != null ? avatarRoot.name : comp.gameObject.name);
                var meshBase = Sanitize(sourceMesh.name);
                var assetBaseName = $"{prefix}_{meshBase}_SubdivL{levels}";
                var assetPath = $"{OutputFolder}/{assetBaseName}.asset";

                // 资产名与文件名严格保持一致，避免 Unity 导入告警
                subdivided.name = assetBaseName;

                // 记录当前 SkinnedMeshRenderer 上已调好的形态键权重，换网格后无损还原
                var savedWeights = CaptureBlendShapeWeights(smr);

                // 关键修复：绝对不能对已加载 GPU 缓冲的 Mesh 资产调用 EditorUtility.CopySerialized！
                // CopySerialized 不会重建 DX11 原生顶点缓冲与 SkinnedMeshRenderer 的 GPU 蒙皮 ComputeBuffer，
                // 在顶点数变化后会触发 CopyBuffer() 大小不匹配与 "does not match the expected mesh data size and vertex stride" 导致网格消失。
                // 先从渲染器解绑旧网格并删除旧资产，再 CreateAsset 创建全新资产即可保证 GPU 缓冲与步长 100% 一致。
                Undo.IncrementCurrentGroup();
                Undo.SetCurrentGroupName("SPS 提前生成预细分网格");
                Undo.RecordObject(smr, "替换预细分网格");
                Undo.RecordObject(comp, "记录预细分网格引用");

                var existing = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
                if (existing != null)
                {
                    if (smr.sharedMesh == existing)
                    {
                        smr.sharedMesh = null;
                    }
                    AssetDatabase.DeleteAsset(assetPath);
                }

                subdivided.UploadMeshData(false);
                AssetDatabase.CreateAsset(subdivided, assetPath);
                AssetDatabase.SaveAssets();
                var finalAsset = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath) ?? subdivided;

                tess.preSubdividedOriginalMesh = sourceMesh;
                tess.preSubdividedMeshAsset = finalAsset;
                tess.buildTimeSubdivLevels = 0; // 已提前细分，构建期无需重复计算

                // 先置空再赋值，强制 SkinnedMeshRenderer 重建 GPU 蒙皮缓冲区与顶点步长
                smr.sharedMesh = null;
                smr.sharedMesh = finalAsset;
                RestoreBlendShapeWeights(smr, savedWeights);

                EditorUtility.SetDirty(smr);
                EditorUtility.SetDirty(comp);

                summary = $"预细分完成（{levels} 阶）：{origVerts:N0} → {finalAsset.vertexCount:N0} 顶点，保留全部 {finalAsset.blendShapeCount} 个形态键。\n已保存至：{assetPath}";
                Debug.Log("[SPS Socket Tug] " + summary);
                return true;
            }
            catch (Exception e)
            {
                summary = "预细分失败：" + e.Message;
                Debug.LogError("[SPS Socket Tug] " + summary + "\n" + e);
                return false;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        internal static bool RestoreOriginalMesh(SpsSocketTugComponent comp, out string summary)
        {
            summary = string.Empty;
            if (comp == null || comp.targetMesh == null || comp.tessellation == null || comp.tessellation.preSubdividedOriginalMesh == null)
            {
                summary = "没有可还原的原始网格记录。";
                return false;
            }

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("SPS 还原原始网格");
            Undo.RecordObject(comp.targetMesh, "还原原始网格");
            Undo.RecordObject(comp, "清除预细分网格引用");

            var orig = comp.tessellation.preSubdividedOriginalMesh;
            var savedWeights = CaptureBlendShapeWeights(comp.targetMesh);
            comp.targetMesh.sharedMesh = null;
            comp.targetMesh.sharedMesh = orig;
            RestoreBlendShapeWeights(comp.targetMesh, savedWeights);
            comp.tessellation.preSubdividedMeshAsset = null;
            comp.tessellation.preSubdividedOriginalMesh = null;

            EditorUtility.SetDirty(comp.targetMesh);
            EditorUtility.SetDirty(comp);

            summary = $"已还原原始网格「{orig.name}」（{orig.vertexCount:N0} 顶点）。";
            Debug.Log("[SPS Socket Tug] " + summary);
            return true;
        }

        private static System.Collections.Generic.Dictionary<string, float> CaptureBlendShapeWeights(SkinnedMeshRenderer smr)
        {
            var map = new System.Collections.Generic.Dictionary<string, float>(StringComparer.Ordinal);
            if (smr == null || smr.sharedMesh == null) return map;
            var mesh = smr.sharedMesh;
            var count = mesh.blendShapeCount;
            for (var i = 0; i < count; i++)
            {
                var w = smr.GetBlendShapeWeight(i);
                if (Mathf.Abs(w) > 1e-4f)
                {
                    map[mesh.GetBlendShapeName(i)] = w;
                }
            }
            return map;
        }

        private static void RestoreBlendShapeWeights(SkinnedMeshRenderer smr, System.Collections.Generic.Dictionary<string, float> map)
        {
            if (smr == null || smr.sharedMesh == null || map == null || map.Count == 0) return;
            var mesh = smr.sharedMesh;
            foreach (var kv in map)
            {
                var idx = mesh.GetBlendShapeIndex(kv.Key);
                if (idx >= 0) smr.SetBlendShapeWeight(idx, kv.Value);
            }
        }

        private static string Sanitize(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "Mesh";
            var chars = raw.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
            {
                if (!char.IsLetterOrDigit(chars[i]) && chars[i] != '_' && chars[i] != '-')
                {
                    chars[i] = '_';
                }
            }
            return new string(chars);
        }
    }
}
