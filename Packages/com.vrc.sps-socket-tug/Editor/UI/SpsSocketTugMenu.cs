using UnityEditor;
using UnityEngine;
using Vrc.SpsSocketTug;

namespace Vrc.SpsSocketTug.Editor.UI
{
    /// <summary>
    /// Tools 顶栏菜单入口（不向 Hierarchy / Scene 右键菜单注入任何项，避免右键模型时触发验证卡顿）。
    /// </summary>
    internal static class SpsSocketTugMenu
    {
        private const string ToolsMenuRoot = "Tools/SPS Socket Tug/";

        [MenuItem(ToolsMenuRoot + "创建 SPS Tug", false, 10)]
        private static void CreateSpsTugObject()
        {
            Undo.IncrementCurrentGroup();
            var group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Create SPS Tug");

            var go = new GameObject("SPS Tug");
            Undo.RegisterCreatedObjectUndo(go, "Create SPS Tug");

            var parentGo = Selection.activeGameObject;
            if (parentGo != null && parentGo.scene.IsValid())
            {
                go.transform.SetParent(parentGo.transform, false);
            }

            var component = Undo.AddComponent<SpsSocketTugComponent>(go);
            if (component != null)
            {
                var socket = Core.SpsTugSocketResolver.ResolveSocketComponent(component);
                if (socket != null && component.targetSpsSocket != socket.gameObject)
                {
                    Undo.RecordObject(component, "指定 SPS Socket");
                    component.targetSpsSocket = socket.gameObject;
                }

                SpsTugUiUtil.AutoWire(component, out _);
                EditorUtility.SetDirty(component);
            }

            Undo.CollapseUndoOperations(group);
            Selection.activeGameObject = go;
            EditorGUIUtility.PingObject(go);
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
    }
}
