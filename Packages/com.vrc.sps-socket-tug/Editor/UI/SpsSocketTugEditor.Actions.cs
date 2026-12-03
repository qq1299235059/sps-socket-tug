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
        // 序列化写回与按钮操作（全部支持 Undo + 多选 + 60fps 极速滑杆）
        // ==================================================================

        private static bool RequiresFullPreviewRebuild(string propPath)
        {
            return propPath == "tessellation.maxTessellationFactor" || propPath == "tessellation.phongSmoothing";
        }

        private void ApplyFloatToAll(string path, float value)
        {
            var prop = serializedObject.FindProperty(path);
            if (prop == null) return;
            _skipNextTrackInvalidate = true;
            prop.floatValue = value;
            serializedObject.ApplyModifiedProperties();
            if (_preview != null)
            {
                if (RequiresFullPreviewRebuild(path)) _preview.Invalidate();
                else _preview.ReevaluateDeformationOnly();
            }
            SceneView.RepaintAll();
        }

        private void ApplyIntToAll(string path, int value)
        {
            var prop = serializedObject.FindProperty(path);
            if (prop == null) return;
            prop.intValue = value;
            serializedObject.ApplyModifiedProperties();
            if (_preview != null) _preview.Invalidate();
            RefreshAllFromComponent();
            SceneView.RepaintAll();
        }

        private void ApplyEnumToAll(string path, int value)
        {
            var prop = serializedObject.FindProperty(path);
            if (prop == null) return;
            prop.enumValueIndex = value;
            serializedObject.ApplyModifiedProperties();
            if (_preview != null) _preview.Invalidate();
            RefreshAllFromComponent();
            SceneView.RepaintAll();
        }

        private void ApplyBoolToAll(string path, bool value)
        {
            var prop = serializedObject.FindProperty(path);
            if (prop == null) return;
            prop.boolValue = value;
            serializedObject.ApplyModifiedProperties();
            if (_preview != null) _preview.Invalidate();
            RefreshAllFromComponent();
            SceneView.RepaintAll();
        }

        private void ApplyStringToAll(string path, string value)
        {
            var prop = serializedObject.FindProperty(path);
            if (prop == null) return;
            prop.stringValue = value ?? string.Empty;
            serializedObject.ApplyModifiedProperties();
            RefreshAllFromComponent();
        }

        private void ApplyVector3ToAll(string path, Vector3 value)
        {
            var prop = serializedObject.FindProperty(path);
            if (prop == null) return;
            prop.vector3Value = value;
            serializedObject.ApplyModifiedProperties();
            if (_preview != null) _preview.Invalidate();
            SceneView.RepaintAll();
        }

        private void ApplyObjectRefToAll(string path, UnityEngine.Object value)
        {
            var prop = serializedObject.FindProperty(path);
            if (prop == null) return;
            prop.objectReferenceValue = value;
            serializedObject.ApplyModifiedProperties();
            if (_preview != null) _preview.Invalidate();
            RefreshAllFromComponent();
            SceneView.RepaintAll();
        }

        private void SetSubmeshAuto(bool isAuto)
        {
            ApplyBoolToAll("tessellation.autoDetectSubmeshIndex", isAuto);
        }

        private void SetMaskChannelView(MaskChannelPreviewElement.ChannelView view)
        {
            _maskChannelView = view;
            var comp = FirstComponent;
            if (comp != null) RefreshMaskThumb(comp);
        }

        private void SetBackendMode(SpsTugBackendMode mode)
        {
            ApplyEnumToAll("backendMode", (int)mode);
        }

        private void OpenPreTugBlendShapePicker()
        {
            var comp = FirstComponent;
            if (comp == null) return;
            var current = comp.blendShapes != null ? comp.blendShapes.preTugBlendShapeName : string.Empty;
            SpsBlendShapePickerPopup.Show(_preTugPickerBtn.worldBound, comp.targetMesh, current, chosen =>
            {
                ApplyStringToAll("blendShapes.preTugBlendShapeName", chosen);
            });
        }

        private void AddExtraBlendShapeEntry()
        {
            var comp = FirstComponent;
            if (comp == null) return;
            Undo.RecordObject(comp, "Add Extra BlendShape");
            if (comp.blendShapes == null) comp.blendShapes = new SpsTugBlendShapeSettings();
            if (comp.blendShapes.extraBlendShapes == null) comp.blendShapes.extraBlendShapes = new List<SpsTugExtraBlendShape>();
            comp.blendShapes.extraBlendShapes.Add(new SpsTugExtraBlendShape { targetWeight = 100f, scaleWithPull = true });
            EditorUtility.SetDirty(comp);
            serializedObject.Update();
            if (_preview != null) _preview.Invalidate();
            RefreshAllFromComponent();
            SceneView.RepaintAll();
        }

        private void RemoveExtraBlendShapeEntry(int index)
        {
            var comp = FirstComponent;
            if (comp == null || comp.blendShapes?.extraBlendShapes == null) return;
            if (index < 0 || index >= comp.blendShapes.extraBlendShapes.Count) return;
            Undo.RecordObject(comp, "Remove Extra BlendShape");
            comp.blendShapes.extraBlendShapes.RemoveAt(index);
            EditorUtility.SetDirty(comp);
            serializedObject.Update();
            if (_preview != null) _preview.Invalidate();
            RefreshAllFromComponent();
            SceneView.RepaintAll();
        }

        private void SetExtraBlendShapeName(int index, string name)
        {
            var comp = FirstComponent;
            if (comp?.blendShapes?.extraBlendShapes == null || index >= comp.blendShapes.extraBlendShapes.Count) return;
            Undo.RecordObject(comp, "Select Extra BlendShape");
            comp.blendShapes.extraBlendShapes[index].blendShapeName = name ?? string.Empty;
            EditorUtility.SetDirty(comp);
            serializedObject.Update();
            if (_preview != null) _preview.Invalidate();
            RefreshAllFromComponent();
            SceneView.RepaintAll();
        }

        private void SetExtraBlendShapeWeight(int index, float weight)
        {
            var comp = FirstComponent;
            if (comp?.blendShapes?.extraBlendShapes == null || index >= comp.blendShapes.extraBlendShapes.Count) return;
            _skipNextTrackInvalidate = true;
            Undo.RecordObject(comp, "Adjust Extra BlendShape Weight");
            comp.blendShapes.extraBlendShapes[index].targetWeight = weight;
            EditorUtility.SetDirty(comp);
            if (_preview != null) _preview.ReevaluateDeformationOnly();
            SceneView.RepaintAll();
        }

        private void SetExtraBlendShapeScaleWithPull(int index, bool scaleWithPull)
        {
            var comp = FirstComponent;
            if (comp?.blendShapes?.extraBlendShapes == null || index >= comp.blendShapes.extraBlendShapes.Count) return;
            Undo.RecordObject(comp, "Toggle Extra BlendShape ScaleWithPull");
            comp.blendShapes.extraBlendShapes[index].scaleWithPull = scaleWithPull;
            EditorUtility.SetDirty(comp);
            serializedObject.Update();
            if (_preview != null) _preview.ReevaluateDeformationOnly();
            RefreshAllFromComponent();
            SceneView.RepaintAll();
        }

        private void SetExtraBlendShapePullRange(int index, float triggerMeters, float fullMeters)
        {
            var comp = FirstComponent;
            if (comp?.blendShapes?.extraBlendShapes == null || index >= comp.blendShapes.extraBlendShapes.Count) return;
            _skipNextTrackInvalidate = true;
            Undo.RecordObject(comp, "Adjust Extra BlendShape Pull Range");
            var entry = comp.blendShapes.extraBlendShapes[index];
            entry.triggerPullDistance = Mathf.Max(0f, triggerMeters);
            entry.fullPullDistance = Mathf.Max(entry.triggerPullDistance, fullMeters);
            EditorUtility.SetDirty(comp);
            if (_preview != null) _preview.ReevaluateDeformationOnly();
            SceneView.RepaintAll();
        }

        private void SetExtraBlendShapeHold(int index, bool hold)
        {
            var comp = FirstComponent;
            if (comp?.blendShapes?.extraBlendShapes == null || index >= comp.blendShapes.extraBlendShapes.Count) return;
            _skipNextTrackInvalidate = true;
            Undo.RecordObject(comp, "Toggle Extra BlendShape Hold");
            comp.blendShapes.extraBlendShapes[index].holdDuringSnapBack = hold;
            EditorUtility.SetDirty(comp);
        }

        private void SetExtraBlendShapeRenderer(int index, SkinnedMeshRenderer smr)
        {
            var comp = FirstComponent;
            if (comp?.blendShapes?.extraBlendShapes == null || index >= comp.blendShapes.extraBlendShapes.Count) return;
            Undo.RecordObject(comp, "Change Extra BlendShape Renderer");
            comp.blendShapes.extraBlendShapes[index].renderer = smr;
            EditorUtility.SetDirty(comp);
            serializedObject.Update();
            if (_preview != null) _preview.Invalidate();
            RefreshAllFromComponent();
            SceneView.RepaintAll();
        }

        private void ShowSocketMenu(SpsSocketTugComponent component)
        {
            if (component == null) return;

            var avatarRoot = SpsTugUiUtil.FindAvatarRoot(component.gameObject);
            List<Component> sockets;
            try
            {
                sockets = SpsTugSocketResolver.FindAllSocketsInAvatar(avatarRoot);
            }
            catch (Exception e)
            {
                EditorUtility.DisplayDialog(SpsTugUiUtil.DisplayName, e.Message, "OK");
                return;
            }

            if (sockets == null || sockets.Count == 0)
            {
                EditorUtility.DisplayDialog(
                    SpsTugUiUtil.DisplayName,
                    T("未在当前 Avatar 中找到 VRCFury SPS Socket。\n请先用 VRCFury 添加一个 SPS Socket，再重新选择。",
                      "このアバター内に VRCFury SPS Socket が見つかりません。先に追加してください。",
                      "No VRCFury SPS Socket found on this avatar. Please add one first.",
                      "이 아바타에서 VRCFury SPS 소켓을 찾을 수 없습니다. 먼저 추가해 주세요."),
                    "OK");
                return;
            }

            var menu = new GenericMenu();
            foreach (var socket in sockets)
            {
                if (socket == null) continue;
                var path = SpsTugUiUtil.GetRelativePath(avatarRoot != null ? avatarRoot.transform : null, socket.transform);
                var captured = socket.gameObject;
                var selected = component.targetSpsSocket == captured;
                menu.AddItem(new GUIContent(path), selected, () => ApplyObjectRefToAll("targetSpsSocket", captured));
            }

            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent(T("清除 Socket 引用", "Socket 参照をクリア", "Clear Socket Reference", "소켓 참조 지우기")), component.targetSpsSocket == null,
                () => ApplyObjectRefToAll("targetSpsSocket", null));
            menu.ShowAsContext();
        }

        private void AutoLocateBody()
        {
            var assigned = 0;
            foreach (var obj in targets)
            {
                var comp = obj as SpsSocketTugComponent;
                if (comp == null) continue;
                var body = SpsTugUiUtil.FindBodyRenderer(SpsTugUiUtil.FindAvatarRoot(comp.gameObject));
                if (body == null) continue;
                Undo.RecordObject(comp, "Auto Locate Body");
                comp.targetMesh = body;
                EditorUtility.SetDirty(comp);
                assigned++;
            }

            serializedObject.Update();
            if (_preview != null) _preview.Invalidate();
            RefreshAllFromComponent();
            SceneView.RepaintAll();

            if (assigned == 0)
            {
                EditorUtility.DisplayDialog(SpsTugUiUtil.DisplayName,
                    T("未能在当前 Avatar 下找到蒙皮网格，请手动拖入 Target Mesh。",
                      "アバター内に SkinnedMeshRenderer が見つかりません。手動で割り当ててください。",
                      "Could not find a SkinnedMeshRenderer under this avatar. Please assign Target Mesh manually.",
                      "아바타에서 SkinnedMeshRenderer를 찾지 못했습니다. 수동으로 지정해 주세요."),
                    "OK");
            }
        }

        private void AutoFillFromThisObject()
        {
            foreach (var obj in targets)
            {
                if (obj is SpsSocketTugComponent comp) SpsTugUiUtil.AutoWire(comp, out _);
            }

            serializedObject.Update();
            if (_preview != null) _preview.Invalidate();
            RefreshAllFromComponent();
            SceneView.RepaintAll();
        }

        private void OptimizeMaskImport()
        {
            var lastMsg = string.Empty;
            foreach (var obj in targets)
            {
                if (obj is SpsSocketTugComponent comp && comp.stretchMask != null)
                {
                    SpsTugUiUtil.TryOptimizeMaskImport(comp.stretchMask, out lastMsg);
                }
            }

            serializedObject.Update();
            if (_preview != null) _preview.Invalidate();
            RefreshAllFromComponent();
            SceneView.RepaintAll();
            if (!string.IsNullOrEmpty(lastMsg)) Debug.Log("[SPS Socket Tug] " + lastMsg);
        }

        private void FixMeshReadWrite(Mesh mesh)
        {
            if (SpsTugUiUtil.TryEnableMeshReadWrite(mesh, out var message))
            {
                if (_preview != null) _preview.Invalidate();
                RefreshAllFromComponent();
                SceneView.RepaintAll();
                Debug.Log("[SPS Socket Tug] " + message);
            }
            else
            {
                EditorUtility.DisplayDialog(SpsTugUiUtil.DisplayName, message, "OK");
            }
        }

        private void RunManualPreSubdivide()
        {
            var comp = FirstComponent;
            if (comp == null) return;

            var lv = comp.tessellation != null && comp.tessellation.buildTimeSubdivLevels > 0
                ? comp.tessellation.buildTimeSubdivLevels
                : 1;

            var ok = SpsTugPreSubdivideUtil.PreSubdivideAndSave(comp, lv, out var msg);
            serializedObject.Update();
            if (_preview != null) _preview.Invalidate();
            RefreshAllFromComponent();
            SceneView.RepaintAll();
            EditorUtility.DisplayDialog(SpsTugUiUtil.DisplayName, msg, ok ? "OK" : "Close");
        }

        private void RunRestoreOriginalMesh()
        {
            var comp = FirstComponent;
            if (comp == null) return;

            var ok = SpsTugPreSubdivideUtil.RestoreOriginalMesh(comp, out var msg);
            serializedObject.Update();
            if (_preview != null) _preview.Invalidate();
            RefreshAllFromComponent();
            SceneView.RepaintAll();
            if (!ok) EditorUtility.DisplayDialog(SpsTugUiUtil.DisplayName, msg, "OK");
        }

        private void RunImportPreset()
        {
            var list = new List<SpsSocketTugComponent>();
            if (targets != null)
            {
                foreach (var obj in targets)
                {
                    if (obj is SpsSocketTugComponent c) list.Add(c);
                }
            }

            if (list.Count == 0 && FirstComponent != null) list.Add(FirstComponent);
            if (!SpsTugPresetUtil.ImportWithDialog(list.ToArray(), out _)) return;

            serializedObject.Update();
            if (_preview != null) _preview.Invalidate();
            RefreshAllFromComponent();
            SceneView.RepaintAll();
        }

        private void FocusSocket(SpsSocketTugComponent component)
        {
            if (component == null) return;
            var targetGo = component.targetSpsSocket;
            if (targetGo == null)
            {
                var sock = SpsTugSocketResolver.ResolveSocketComponent(component);
                if (sock != null) targetGo = sock.gameObject;
            }

            if (targetGo == null)
            {
                EditorUtility.DisplayDialog(SpsTugUiUtil.DisplayName,
                    T("尚未指定有效的 SPS Socket。", "有効な SPS Socket が設定されていません。", "No valid SPS Socket assigned.", "유효한 SPS 소켓이 지정되지 않았습니다."),
                    "OK");
                return;
            }

            EditorGUIUtility.PingObject(targetGo);
            var view = SceneView.lastActiveSceneView;
            if (view != null)
            {
                view.LookAt(targetGo.transform.position, view.rotation, 0.25f);
                view.Repaint();
            }
        }

    }
}
