using System.Collections.Generic;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;
using Vrc.SpsSocketTug.Editor.Core;
using Vrc.SpsSocketTug.Editor.VrcFuryInterop;

namespace Vrc.SpsSocketTug.Editor.Plugin
{
    /// <summary>校验结果（供 NDMF 控制台与 Inspector 诊断横幅共用）。</summary>
    internal sealed class SpsTugDiagnostics
    {
        public readonly List<string> Errors = new List<string>();
        public readonly List<string> Warnings = new List<string>();

        public bool HasErrors => Errors.Count > 0;

        public void Error(string message) => Errors.Add(message);
        public void Warn(string message) => Warnings.Add(message);

        public string Join()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var e in Errors) sb.Append("  ✗ ").AppendLine(e);
            foreach (var w in Warnings) sb.Append("  ! ").AppendLine(w);
            return sb.ToString();
        }
    }

    /// <summary>
    /// 构建期校验器：在改动任何资产之前，先把用户配置问题以人类可读的方式报告出来。
    /// </summary>
    internal static class SpsTugValidator
    {
        public const string LogPrefix = "[SPS Socket Tug]";

        public static SpsTugDiagnostics Validate(SpsSocketTugComponent comp)
        {
            var diag = new SpsTugDiagnostics();
            if (comp == null)
            {
                diag.Error("组件为空");
                return diag;
            }

            var where = Describe(comp);

#if !SPS_TUG_HAS_VRCFURY
            diag.Error($"{where}：未检测到 VRCFury（com.vrcfury.vrcfury）。本插件需要 VRCFury 提供 SPS Socket 深度/速度参数注入，请通过 VCC 安装 VRCFury。");
#endif

            if (comp.targetMesh == null)
            {
                diag.Error($"{where}：未指定目标网格（Target Mesh）。请拖入 Avatar 的 Body 蒙皮网格。");
            }

            if (comp.stretchMask == null)
            {
                diag.Error($"{where}：未指定拉扯区域遮罩（Stretch Mask）。请拖入 UV0 黑白灰度或 RGBA 遮罩（可点击「绘制规范」查看标准）。");
            }

            if (comp.targetSpsSocket == null && SpsTugSocketResolver.ResolveSocketComponent(comp) == null)
            {
                diag.Error($"{where}：未找到 VRCFury SPS Socket。请把本组件挂到 SPS Socket 物体上，或指定目标 Socket。");
            }

            if (comp.targetMesh != null)
            {
                var mesh = comp.targetMesh.sharedMesh;
                if (mesh == null)
                {
                    diag.Error($"{where}：目标 SkinnedMeshRenderer 上没有网格。");
                }
                else if (!SpsTugMeshUtil.IsReadable(mesh))
                {
                    diag.Error($"{where}：网格「{mesh.name}」没有开启 Read/Write Enabled，构建期无法读取顶点。" +
                               "请在 FBX 的 Model 导入设置中勾选 Read/Write，或使用 Inspector 的一键修复按钮。");
                }

                if (comp.targetMesh.sharedMaterials == null || comp.targetMesh.sharedMaterials.Length == 0)
                {
                    diag.Warn($"{where}：目标渲染器没有任何材质。");
                }

                if (mesh != null)
                {
                    if (mesh.uv == null || mesh.uv.Length != mesh.vertexCount)
                    {
                        diag.Error($"{where}：网格「{mesh.name}」缺少 UV0，无法采样拉伸遮罩。" +
                                   "请在建模软件中展开 UV 后重新导入。");
                    }

                    if (mesh.subMeshCount == 0)
                    {
                        diag.Error($"{where}：网格「{mesh.name}」没有任何 Submesh。");
                    }
                }

                if (comp.targetMesh.transform.root != comp.transform.root)
                {
                    diag.Warn($"{where}：目标网格与组件不在同一个 Avatar 根节点下，构建时可能被分离处理。");
                }
            }

            // Socket 类型提示：Ring 型 Socket 在 SPS3 中允许双向进入，
            // 而本工具的漏斗朝向只按 Socket 的 +Z 单向处理。
            var socketComponent = SpsTugSocketResolver.ResolveSocketComponent(comp);
            if (socketComponent != null && VrcFuryReflectionAdapter.TryReadSocketAddLight(socketComponent, out var text))
            {
                if (text == "Ring" || text == "RingOneWay")
                {
                    diag.Warn($"{where}：目标 Socket 类型为 {text}，SPS3 允许塞子从反方向进入；" +
                               "本工具的拔出漏斗只按 Socket 的 +Z 方向处理，反向拔出不会带动网格。");
                }
                else if (text == "None")
                {
                    diag.Warn($"{where}：目标 Socket 的形变功能被关闭（Add Light = None），SPS 不会产生测量数据。");
                }
            }

            if (comp.stretchMask != null)
            {
                var importer = UnityEditor.AssetImporter.GetAtPath(
                    UnityEditor.AssetDatabase.GetAssetPath(comp.stretchMask)) as UnityEditor.TextureImporter;
                if (importer != null)
                {
                    if (importer.sRGBTexture && comp.maskChannelMode == SpsTugMaskChannelMode.FourChannelRGBA)
                    {
                        diag.Warn($"{where}：遮罩贴图勾选了 sRGB，构建时将自动按线性数据解码；建议点击「优化贴图导入设置」永久修正。");
                    }

                    if (importer.textureCompression != UnityEditor.TextureImporterCompression.Uncompressed)
                    {
                        diag.Warn($"{where}：遮罩贴图使用了压缩格式（DXT/BC），位移后可能出现色块阶梯。建议设为 None (RGBA32) 或 BC7。");
                    }
                }
            }

            var geo = comp.geometry;
            if (geo != null)
            {
                if (geo.maxPullDistance <= Mathf.Abs(geo.pullStartDepth))
                {
                    diag.Warn($"{where}：最大拉出距离小于起拉深度，拔出过程几乎不会产生明显位移。");
                }

                if (geo.maxPullDistance > 0.12f)
                {
                    diag.Warn($"{where}：最大拉出距离 {geo.maxPullDistance * 1000f:F0}mm 偏大，可能拉扯过度导致穿模。");
                }
            }

            var bs = comp.blendShapes;
            if (bs != null)
            {
                if (bs.menuInstallTarget != null && !(bs.menuInstallTarget is VRCExpressionsMenu))
                {
                    if (!ModularAvatarMenuAdapter.TryResolveTargetMenuItemObject(bs.menuInstallTarget, out var targetMenuGo))
                    {
                        diag.Warn($"{where}：MA 目标菜单「{bs.menuInstallTarget.name}」既不是 VRCExpressionsMenu 资产，也不包含 MA Menu Item 组件，构建时将回退为默认安装。");
                    }
                    else
                    {
                        var root = comp.transform.root;
                        if (root != null && !targetMenuGo.transform.IsChildOf(root))
                        {
                            diag.Warn($"{where}：MA 目标菜单物体「{targetMenuGo.name}」不在当前 Avatar 层级下，构建时将回退为默认安装。");
                        }
                    }
                }

                var targetMeshAsset = comp.targetMesh != null ? comp.targetMesh.sharedMesh : null;
                if (bs.enableWrapWheel)
                {
                    if (string.IsNullOrEmpty(bs.preTugBlendShapeName))
                    {
                        diag.Warn($"{where}：已启用半径调节轮盘，但尚未选择要绑定的形态键。");
                    }
                    else if (targetMeshAsset != null && targetMeshAsset.GetBlendShapeIndex(bs.preTugBlendShapeName) < 0)
                    {
                        diag.Warn($"{where}：网格「{targetMeshAsset.name}」上找不到轮盘绑定的形态键「{bs.preTugBlendShapeName}」。");
                    }
                }

                if (bs.extraBlendShapes != null)
                {
                    for (var i = 0; i < bs.extraBlendShapes.Count; i++)
                    {
                        var entry = bs.extraBlendShapes[i];
                        if (entry == null || string.IsNullOrEmpty(entry.blendShapeName)) continue;
                        var entryRenderer = entry.renderer != null ? entry.renderer : comp.targetMesh;
                        var entryMesh = entryRenderer != null ? entryRenderer.sharedMesh : null;
                        if (entryMesh != null && entryMesh.GetBlendShapeIndex(entry.blendShapeName) < 0)
                        {
                            diag.Warn($"{where}：修正形态键 #{i + 1}「{entry.blendShapeName}」在网格「{entryMesh.name}」上不存在。");
                        }
                    }
                }
            }

            return diag;
        }

        public static string Describe(SpsSocketTugComponent comp)
        {
            if (comp == null) return "(null)";
            var path = comp.gameObject.name;
            var t = comp.transform.parent;
            while (t != null)
            {
                path = t.name + "/" + path;
                t = t.parent;
            }

            return path;
        }
    }
}
