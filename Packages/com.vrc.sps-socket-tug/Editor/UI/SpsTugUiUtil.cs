using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using Vrc.SpsSocketTug;
using Vrc.SpsSocketTug.Editor.Core;
#if VRC_SDK_VRCSDK3
using VRC.SDK3.Avatars.Components;
#endif

namespace Vrc.SpsSocketTug.Editor.UI
{
    /// <summary>
    /// Inspector / 烘焙窗口 / 菜单共用的编辑器辅助函数。
    /// 这里的所有操作都在 Editor 层完成：不改动 FBX、材质、动画控制器等用户资产。
    /// </summary>
    internal static class SpsTugUiUtil
    {
        internal const string DisplayName = "SPS Socket Tug";
        internal const string DefaultMaskFolder = "Assets/SpsTugMasks";

        // ------------------------------------------------------------------
        // Avatar / 网格定位
        // ------------------------------------------------------------------

        /// <summary>找到最近的 VRCAvatarDescriptor；没有 VRC SDK 或找不到时退回 Transform 根节点。</summary>
        internal static GameObject FindAvatarRoot(GameObject context)
        {
            if (context == null) return null;

#if VRC_SDK_VRCSDK3
            var descriptor = context.GetComponentInParent<VRCAvatarDescriptor>(true);
            if (descriptor != null) return descriptor.gameObject;
#endif

            var root = context.transform.root;
            return root != null ? root.gameObject : context;
        }

        /// <summary>
        /// 自动定位 Body：优先名字为 Body（忽略大小写）的 SkinnedMeshRenderer，
        /// 其次是名字包含 Body 的，最后回退到三角形数量最大的网格。
        /// </summary>
        internal static SkinnedMeshRenderer FindBodyRenderer(GameObject avatarRoot)
        {
            if (avatarRoot == null) return null;

            var renderers = avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            SkinnedMeshRenderer best = null;
            long bestScore = -1;

            foreach (var renderer in renderers)
            {
                if (renderer == null || renderer.sharedMesh == null) continue;

                var score = (long)CountTriangles(renderer.sharedMesh);
                var objectName = renderer.gameObject.name ?? string.Empty;

                if (string.Equals(objectName, "Body", StringComparison.OrdinalIgnoreCase))
                {
                    score += 2000000000L;
                }
                else if (objectName.IndexOf("body", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    score += 1000000000L;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    best = renderer;
                }
            }

            return best;
        }

        /// <summary>网格三角形数量（不依赖 Read/Write，避免读取失败时污染控制台）。</summary>
        internal static int CountTriangles(Mesh mesh)
        {
            if (mesh == null) return 0;

            long total = 0;
            try
            {
                var subMeshCount = mesh.subMeshCount;
                for (var i = 0; i < subMeshCount; i++)
                {
                    total += mesh.GetIndexCount(i) / 3L;
                }
            }
            catch (Exception)
            {
                total = 0;
            }

            if (total <= 0) total = mesh.vertexCount;
            if (total > int.MaxValue) total = int.MaxValue;
            return (int)total;
        }

        internal static string GetRelativePath(Transform root, Transform node)
        {
            if (node == null) return "(null)";
            if (root == null || node == root) return node.name;

            var stack = new List<string>();
            for (var t = node; t != null && t != root; t = t.parent)
            {
                stack.Add(t.name);
            }

            stack.Reverse();
            return string.Join("/", stack.ToArray());
        }

        // ------------------------------------------------------------------
        // 选择辅助
        // ------------------------------------------------------------------

        internal static SpsSocketTugComponent FindComponentInSelection()
        {
            var objects = Selection.gameObjects;
            if (objects != null)
            {
                foreach (var go in objects)
                {
                    if (go == null) continue;
                    var direct = go.GetComponent<SpsSocketTugComponent>();
                    if (direct != null) return direct;
                    var inParent = go.GetComponentInParent<SpsSocketTugComponent>();
                    if (inParent != null) return inParent;
                }
            }

            if (Selection.activeGameObject != null)
            {
                return Selection.activeGameObject.GetComponentInParent<SpsSocketTugComponent>();
            }

            return null;
        }

        internal static void SelectObject(UnityEngine.Object obj)
        {
            if (obj == null) return;
            Selection.activeObject = obj;
            EditorGUIUtility.PingObject(obj);
        }

        // ------------------------------------------------------------------
        // 自动填充（Reset 同款逻辑，但会写 Undo）
        // ------------------------------------------------------------------

        internal static bool AutoWire(SpsSocketTugComponent comp, out string report)
        {
            report = string.Empty;
            if (comp == null)
            {
                report = "组件为空。";
                return false;
            }

            Undo.RecordObject(comp, "自动填充 SPS Socket Tug");

            var changed = false;
            var notes = new List<string>();

            if (comp.targetSpsSocket == null)
            {
                var resolved = SpsTugSocketResolver.ResolveSocketComponent(comp);
                if (resolved != null)
                {
                    comp.targetSpsSocket = resolved.gameObject;
                    changed = true;
                    notes.Add("Socket = " + resolved.gameObject.name);
                }
                else
                {
                    notes.Add("未在物体/父级找到 SPS Socket，请手动指定");
                }
            }

            if (comp.targetMesh == null)
            {
                var root = FindAvatarRoot(comp.gameObject);
                var body = FindBodyRenderer(root);
                if (body != null)
                {
                    comp.targetMesh = body;
                    changed = true;
                    notes.Add("Target Mesh = " + body.name);
                }
                else
                {
                    notes.Add("未找到 Body 蒙皮网格，请手动指定");
                }
            }

            if (comp.stretchMask == null)
            {
                notes.Add("遮罩尚未指定，请拖入 UV0 拉扯遮罩（可点击「绘制规范」查看绘制标准）");
            }

            if (changed)
            {
                EditorUtility.SetDirty(comp);
            }

            report = string.Join("；", notes.ToArray());
            return changed;
        }

        // ------------------------------------------------------------------
        // 导入设置修复
        // ------------------------------------------------------------------

        /// <summary>
        /// 把遮罩贴图修正为线性、无压缩、无 Mipmap（仅改导入设置，不重置用户其他设置）。
        /// </summary>
        internal static bool TryOptimizeMaskImport(Texture2D texture, out string message)
        {
            message = string.Empty;
            if (texture == null)
            {
                message = "遮罩贴图为空，无须优化。";
                return false;
            }

            var assetPath = AssetDatabase.GetAssetPath(texture);
            if (string.IsNullOrEmpty(assetPath))
            {
                message = "该贴图不是项目内的资产（可能是运行时生成的内存贴图），无法修改导入设置。";
                return false;
            }

            var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (importer == null)
            {
                message = "无法读取贴图导入器：" + assetPath + "\n请确认该文件仍在 Assets 目录内。";
                return false;
            }

            var changed = false;
            if (importer.sRGBTexture)
            {
                importer.sRGBTexture = false;
                changed = true;
            }

            if (importer.textureCompression != TextureImporterCompression.Uncompressed)
            {
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                changed = true;
            }

            if (importer.mipmapEnabled)
            {
                importer.mipmapEnabled = false;
                changed = true;
            }

            if (!changed)
            {
                message = "「" + texture.name + "」的导入设置已经是最佳状态（线性、无压缩、无 Mipmap）。";
                return true;
            }

            try
            {
                importer.SaveAndReimport();
            }
            catch (Exception e)
            {
                message = "保存贴图导入设置失败：" + e.Message;
                return false;
            }

            message = "已优化「" + texture.name + "」：关闭 sRGB、关闭压缩、关闭 Mipmap。";
            return true;
        }

        /// <summary>尝试把 FBX 的 Model 导入设置改为 Read/Write Enabled（构建期需要读取顶点）。</summary>
        internal static bool TryEnableMeshReadWrite(Mesh mesh, out string message)
        {
            message = string.Empty;
            if (mesh == null)
            {
                message = "网格为空。";
                return false;
            }

            var assetPath = AssetDatabase.GetAssetPath(mesh);
            if (string.IsNullOrEmpty(assetPath))
            {
                message = "该网格不是项目资产，无法自动修改导入设置。";
                return false;
            }

            var importer = AssetImporter.GetAtPath(assetPath) as ModelImporter;
            if (importer == null)
            {
                message = "该网格不是 FBX 模型资产，无法自动开启 Read/Write。\n请在生成该网格的源资产中手动开启。";
                return false;
            }

            if (importer.isReadable)
            {
                message = "网格「" + mesh.name + "」已经开启 Read/Write。";
                return true;
            }

            try
            {
                importer.isReadable = true;
                importer.SaveAndReimport();
            }
            catch (Exception e)
            {
                message = "修改网格导入设置失败：" + e.Message;
                return false;
            }

            message = "已为「" + mesh.name + "」开启 Read/Write 并重新导入。";
            return true;
        }

        // ------------------------------------------------------------------
        // 遮罩输出路径
        // ------------------------------------------------------------------

        internal static string BuildDefaultMaskPath(SpsSocketTugComponent comp)
        {
            var avatarRoot = comp != null ? FindAvatarRoot(comp.gameObject) : null;
            var avatarName = avatarRoot != null ? avatarRoot.name : "Avatar";

            string socketName = null;
            if (comp != null)
            {
                if (comp.targetSpsSocket != null)
                {
                    socketName = comp.targetSpsSocket.name;
                }
                else
                {
                    var socket = SpsTugSocketResolver.ResolveSocketComponent(comp);
                    if (socket != null) socketName = socket.gameObject.name;
                }
            }

            if (string.IsNullOrEmpty(socketName)) socketName = "Socket";

            return DefaultMaskFolder + "/" + SanitizeFileName(avatarName) + "_" + SanitizeFileName(socketName) + "_Mask.png";
        }

        internal static string SanitizeFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "Unnamed";

            var invalid = Path.GetInvalidFileNameChars();
            var chars = name.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
            {
                for (var k = 0; k < invalid.Length; k++)
                {
                    if (chars[i] != invalid[k]) continue;
                    chars[i] = '_';
                    break;
                }
            }

            var result = new string(chars).Trim().Replace(' ', '_');
            return string.IsNullOrEmpty(result) ? "Unnamed" : result;
        }

        internal static bool IsValidAssetPath(string assetPath, out string error)
        {
            error = string.Empty;
            if (string.IsNullOrEmpty(assetPath))
            {
                error = "输出路径为空。";
                return false;
            }

            var normalized = assetPath.Replace('\\', '/').Trim();
            if (!normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                error = "输出路径必须位于项目的 Assets/ 目录下，例如：Assets/SpsTugMasks/Body_Mask.png";
                return false;
            }

            if (normalized.Contains(".."))
            {
                error = "输出路径不能包含「..」。";
                return false;
            }

            if (!normalized.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                error = "输出文件必须是 .png 格式。";
                return false;
            }

            return true;
        }

        internal static string AssetPathToAbsolute(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return null;
            var projectRoot = Directory.GetParent(Application.dataPath);
            if (projectRoot == null) return null;
            var relative = assetPath.Replace('/', Path.DirectorySeparatorChar);
            return Path.Combine(projectRoot.FullName, relative);
        }

        internal static bool EnsureAssetFolder(string folderAssetPath)
        {
            if (string.IsNullOrEmpty(folderAssetPath)) return false;

            var normalized = folderAssetPath.Replace('\\', '/').TrimEnd('/');
            if (normalized.Length == 0) return false;
            if (AssetDatabase.IsValidFolder(normalized)) return true;

            var parts = normalized.Split('/');
            if (parts.Length == 0 || !string.Equals(parts[0], "Assets", StringComparison.OrdinalIgnoreCase)) return false;

            var current = parts[0];
            for (var i = 1; i < parts.Length; i++)
            {
                if (string.IsNullOrEmpty(parts[i])) continue;
                var next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                {
                    var guid = AssetDatabase.CreateFolder(current, parts[i]);
                    if (string.IsNullOrEmpty(guid)) return false;
                }

                current = next;
            }

            return AssetDatabase.IsValidFolder(normalized);
        }

        /// <summary>给进度条/日志用的英文安全模块前缀，避免个别终端对中文进度条编码异常。</summary>
        internal static string ProgressPrefix(string what)
        {
            return "[SPS] " + what;
        }
    }
}
