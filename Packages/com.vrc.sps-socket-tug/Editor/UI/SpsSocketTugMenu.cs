using System;
using UnityEditor;
using UnityEngine;
using Vrc.SpsSocketTug;

namespace Vrc.SpsSocketTug.Editor.UI
{
    /// <summary>
    /// 菜单入口：给选中的物体挂组件、打开遮罩烘焙器、查看 QuickStart。
    /// </summary>
    internal static class SpsSocketTugMenu
    {
        private const string ComponentMenuPath = "GameObject/SPS Socket Tug/添加 SPS Socket Tug 组件";
        private const string ToolsMenuRoot = "Tools/SPS Socket Tug/";

        [MenuItem(ComponentMenuPath, false, 10)]
        private static void AddComponentToSelection()
        {
            var selected = Selection.gameObjects;
            if (selected == null || selected.Length == 0)
            {
                EditorUtility.DisplayDialog(
                    SpsTugUiUtil.DisplayName,
                    "请先在 Hierarchy 中选择要挂载组件的物体。\n推荐直接选中 VRCFury SPS Socket 物体（组件会自动把它填入 Socket 槽位）。",
                    "好");
                return;
            }

            var added = 0;
            var skipped = 0;
            GameObject lastAdded = null;

            foreach (var go in selected)
            {
                if (go == null) continue;

                if (go.GetComponent<SpsSocketTugComponent>() != null)
                {
                    skipped++;
                    continue;
                }

                var component = Undo.AddComponent<SpsSocketTugComponent>(go);
                if (component == null) continue;

                // Reset() 只会把自身填进 Socket 槽位；这里再沿父级解析一次真正的 VRCFury SPS Socket。
                var socket = Vrc.SpsSocketTug.Editor.Core.SpsTugSocketResolver.ResolveSocketComponent(component);
                if (socket != null && component.targetSpsSocket != socket.gameObject)
                {
                    Undo.RecordObject(component, "指定 SPS Socket");
                    component.targetSpsSocket = socket.gameObject;
                }

                SpsTugUiUtil.AutoWire(component, out _);

                EditorUtility.SetDirty(component);
                added++;
                lastAdded = go;
            }

            if (added > 0)
            {
                Selection.activeGameObject = lastAdded;
                SceneView.RepaintAll();
                Debug.Log("[SPS Socket Tug] 已为 " + added + " 个物体添加 SPS Socket Tug 组件" +
                          (skipped > 0 ? "（跳过 " + skipped + " 个已有组件的物体）。" : "。"));
            }
            else if (skipped > 0)
            {
                EditorUtility.DisplayDialog(SpsTugUiUtil.DisplayName, "选中的物体已经挂有 SPS Socket Tug 组件。", "好");
            }
        }

        [MenuItem(ComponentMenuPath, true)]
        private static bool AddComponentToSelectionValidate()
        {
            return Selection.gameObjects != null && Selection.gameObjects.Length > 0;
        }

        [MenuItem(ToolsMenuRoot + "遮罩绘制规范...", false, 1)]
        private static void OpenMaskGuide()
        {
            var component = SpsTugUiUtil.FindComponentInSelection();
            SpsMaskGuideWindow.OpenFor(component);
        }

        [MenuItem(ToolsMenuRoot + "遮罩绘制规范...", true)]
        private static bool OpenMaskGuideValidate()
        {
            return true;
        }

        [MenuItem(ToolsMenuRoot + "自动填充选中组件", false, 2)]
        private static void AutoFillSelected()
        {
            var components = Selection.GetFiltered<SpsSocketTugComponent>(SelectionMode.Editable | SelectionMode.Deep);
            if (components == null || components.Length == 0)
            {
                EditorUtility.DisplayDialog(
                    SpsTugUiUtil.DisplayName,
                    "请先选择挂有 SPS Socket Tug 组件的物体（或在 Hierarchy 中展开选中其子物体）。",
                    "好");
                return;
            }

            var reports = new System.Collections.Generic.List<string>();
            foreach (var component in components)
            {
                if (component == null) continue;

                string report;
                SpsTugUiUtil.AutoWire(component, out report);
                if (!string.IsNullOrEmpty(report)) reports.Add(component.gameObject.name + "：" + report);
            }

            if (reports.Count > 0)
            {
                Debug.Log("[SPS Socket Tug] 自动填充 → " + string.Join(" | ", reports.ToArray()));
            }

            SceneView.RepaintAll();
        }

        [MenuItem(ToolsMenuRoot + "导出预设 (.spstug)...", false, 20)]
        private static void ExportPresetMenu()
        {
            Tools.SpsTugPresetUtil.ExportWithDialog(SpsTugUiUtil.FindComponentInSelection());
        }

        [MenuItem(ToolsMenuRoot + "导入预设 (.spstug)...", false, 21)]
        private static void ImportPresetMenu()
        {
            var comp = SpsTugUiUtil.FindComponentInSelection();
            if (Tools.SpsTugPresetUtil.ImportWithDialog(comp != null ? new[] { comp } : null, out _))
            {
                SceneView.RepaintAll();
            }
        }

        [MenuItem(ToolsMenuRoot + "QuickStart 使用指南", false, 100)]
        private static void OpenQuickStart()
        {
            const string packagePath = "Packages/com.vrc.sps-socket-tug";
            var guideText =
                "三步快速上手：\n" +
                "1. 选中 Avatar 上的 VRCFury SPS Socket 物体，用菜单 GameObject ▸ SPS Socket Tug ▸ 添加 SPS Socket Tug 组件；\n" +
                "2. Inspector 中点击「自动找 Body」，并拖入按「遮罩绘制规范」绘制的黑白灰度或 RGBA 遮罩贴图；\n" +
                "3. 确认顶部显示「已就绪」后直接上传 Avatar。\n\n" +
                "也可以通过 Package Manager 导入 QuickStart 样例（含预制件与完整说明）。";

            try
            {
                // 1) 已通过 Package Manager 导入到 Assets/Samples 的样例。
                var sampleRoot = "Assets/Samples";
                if (System.IO.Directory.Exists(sampleRoot))
                {
                    var files = System.IO.Directory.GetFiles(sampleRoot, "README.md", System.IO.SearchOption.AllDirectories);
                    foreach (var file in files)
                    {
                        if (file.IndexOf("QuickStart", StringComparison.OrdinalIgnoreCase) < 0) continue;

                        var assetPath = file.Replace('\\', '/');
                        var asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(assetPath);
                        if (asset == null) continue;

                        Selection.activeObject = asset;
                        EditorGUIUtility.PingObject(asset);
                        EditorUtility.DisplayDialog("QuickStart 使用指南", guideText + "\n\n样例说明：\n" + assetPath, "好");
                        return;
                    }
                }

                // 2) 尚未导入：直接在资源管理器中定位包内的 Samples~ 目录。
                var info = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(packagePath);
                var sampleFolder = (info != null ? info.resolvedPath : packagePath) + "/Samples~/QuickStart";
                if (System.IO.Directory.Exists(sampleFolder))
                {
                    EditorUtility.RevealInFinder(sampleFolder);
                    EditorUtility.DisplayDialog(
                        "QuickStart 使用指南",
                        guideText + "\n\n样例目录（已在文件管理器中打开）：\n" + sampleFolder,
                        "好");
                    return;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[SPS Socket Tug] 打开 QuickStart 指南失败：" + e.Message);
            }

            EditorUtility.DisplayDialog("QuickStart 使用指南", guideText, "好");
        }
    }
}
