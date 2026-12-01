using System.Linq;
using UnityEditor;
using UnityEngine;
using com.vrcfury.api;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.Tools
{
    /// <summary>
    /// 一键初始装配：
    ///  · 在选中的 Body 网格前方创建一个 VRCFury SPS Socket；
    ///  · 同步挂好 SpsSocketTugComponent 并把 Socket / Mesh 两个槽位填好。
    ///
    /// 这是给「还不知道 SPS Socket 该放哪里」的玩家准备的脚手架。
    /// 全部操作走 Undo 系统，可一键 Ctrl+Z 撤回。遮罩需要玩家自己烘焙或指定。
    /// </summary>
    internal static class SpsTugQuickSetup
    {
        private const string MenuPath = "GameObject/SPS Socket Tug/为选中 Body 一键创建 Socket + Tug";

        [MenuItem(MenuPath, false, 30)]
        private static void SetupOnSelectedBody()
        {
            var renderer = Selection.gameObjects
                .Select(go => go.GetComponent<SkinnedMeshRenderer>())
                .FirstOrDefault(smr => smr != null)
                ?? Selection.activeGameObject?.GetComponentInChildren<SkinnedMeshRenderer>();

            if (renderer == null)
            {
                EditorUtility.DisplayDialog("SPS Socket Tug",
                    "请先在 Hierarchy 里选中一个 SkinnedMeshRenderer（例如 Body）。", "OK");
                return;
            }

            var mesh = renderer.sharedMesh;
            if (mesh == null)
            {
                EditorUtility.DisplayDialog("SPS Socket Tug", "选中的渲染器没有网格。", "OK");
                return;
            }

            Undo.IncrementCurrentGroup();
            var group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("SPS Socket Tug Setup");

            // ---- 1. Socket ----
            var socketGo = new GameObject("SPS Socket (Tug)");
            Undo.RegisterCreatedObjectUndo(socketGo, "Create SPS Socket");
            socketGo.transform.SetParent(renderer.transform.parent != null ? renderer.transform.parent : renderer.transform, false);

            var bounds = renderer.bounds;
            var forward = renderer.transform.forward;
            if (forward.sqrMagnitude < 1e-6f) forward = Vector3.forward;

            socketGo.transform.position = bounds.center + forward.normalized * 0.02f;
            socketGo.transform.rotation = Quaternion.LookRotation(forward.normalized, renderer.transform.up);

            FuryComponents.CreateSocket(socketGo);

            // ---- 2. 配置组件 ----
            var tugGo = new GameObject("SPS Socket Tug");
            Undo.RegisterCreatedObjectUndo(tugGo, "Create SPS Socket Tug");
            tugGo.transform.SetParent(socketGo.transform, false);

            var tug = Undo.AddComponent<Vrc.SpsSocketTug.SpsSocketTugComponent>(tugGo);
            tug.targetSpsSocket = socketGo;
            tug.targetMesh = renderer;
            tug.geometry.autoDetectAxisPolarity = true;
            tug.geometry.maxPullDistance = 0.045f;

            Undo.CollapseUndoOperations(group);
            Selection.activeGameObject = tugGo;

            EditorUtility.DisplayDialog("SPS Socket Tug",
                "已创建 SPS Socket 与 SPS Socket Tug 组件。\n\n" +
                "下一步：在 Inspector 里拖入一张沿模型 UV0 绘制的拉扯遮罩贴图" +
                "（可点击「绘制规范...」查看黑白灰度 / RGBA 通道标准）。\n\n" +
                "提示：Socket 的位置与朝向决定了入口位置，请按角色身体实际情况微调。", "OK");
        }

        [MenuItem(MenuPath, true)]
        private static bool SetupOnSelectedBodyValidate()
        {
            return Selection.gameObjects.Any(go => go.GetComponent<SkinnedMeshRenderer>() != null)
                   || (Selection.activeGameObject != null &&
                       Selection.activeGameObject.GetComponentInChildren<SkinnedMeshRenderer>() != null);
        }

        [MenuItem("Tools/SPS Socket Tug/检查场景内组件状态", false, 12)]
        private static void ReportMissingMasks()
        {
            var components = Object.FindObjectsOfType<Vrc.SpsSocketTug.SpsSocketTugComponent>();
            var report = string.Join("\n", components.Select(c =>
                (c == null ? "(null)" : c.gameObject.name) +
                " | mask: " + (c != null && c.stretchMask != null ? c.stretchMask.name : "<未指定>") +
                " | mesh: " + (c != null && c.targetMesh != null ? c.targetMesh.name : "<未指定>")));

            Debug.Log($"[SPS Socket Tug] 场景内组件 {components.Length} 个：\n{report}");
            EditorUtility.DisplayDialog("SPS Socket Tug", $"场景内共有 {components.Length} 个 SPS Socket Tug 组件，详情见 Console。", "OK");
        }
    }
}
