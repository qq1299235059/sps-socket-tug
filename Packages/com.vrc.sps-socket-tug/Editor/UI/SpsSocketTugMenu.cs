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
    }
}
