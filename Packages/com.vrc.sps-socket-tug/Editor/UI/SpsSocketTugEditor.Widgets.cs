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
        // UI 构造助手
        // ==================================================================

        private static VisualElement CreateCard(string title, string subtitle = null)
        {
            var card = new VisualElement();
            card.AddToClassList("sps-card");

            var titleLbl = new Label(title);
            titleLbl.AddToClassList("sps-card-title");
            card.Add(titleLbl);

            if (!string.IsNullOrEmpty(subtitle))
            {
                var sub = new Label(subtitle);
                sub.AddToClassList("sps-card-subtitle");
                sub.style.marginBottom = 7;
                card.Add(sub);
            }
            else
            {
                titleLbl.style.marginBottom = 6;
            }

            return card;
        }

        private static VisualElement CreateCollapsibleCard(string title, string sessionKey, bool defaultExpanded, out VisualElement content)
        {
            var card = new VisualElement();
            card.AddToClassList("sps-card");

            var expanded = SessionState.GetBool(sessionKey, defaultExpanded);
            var fold = new Foldout { text = title, value = expanded };
            fold.AddToClassList("sps-card-foldout");
            fold.RegisterValueChangedCallback(evt =>
            {
                if (evt.target == fold) SessionState.SetBool(sessionKey, evt.newValue);
            });
            card.Add(fold);
            content = fold.contentContainer;
            return card;
        }

        private static VisualElement CreateSlotHeader(string title, string meta)
        {
            return CreateSlotHeader(title, meta, out _);
        }

        private static VisualElement CreateSlotHeader(string title, string meta, out Label metaLabel)
        {
            var row = new VisualElement();
            row.AddToClassList("sps-slot-label-row");

            var lbl = new Label(title);
            lbl.AddToClassList("sps-slot-label");
            metaLabel = new Label(meta);
            metaLabel.AddToClassList("sps-slot-meta");

            row.Add(lbl);
            row.Add(metaLabel);
            return row;
        }

        private Button CreateStretchPresetBtn(string label, float value)
        {
            var btn = new Button(() =>
            {
                _previewStretch = value;
                SessionState.SetFloat(StretchPrefKey, value);
                _previewStretchSlider.SetValueWithoutNotify(value);
                _previewStretchVal.text = FormatPreviewStretch(value);
                if (_preview != null) _preview.Stretch = value;
                UpdateDiagrams();
                SceneView.RepaintAll();
            }) { text = label };
            btn.AddToClassList("sps-preset-btn");
            return btn;
        }

        private static Button CreateToggleChip(string text, string tooltip, bool initial, Action<bool> onChanged)
        {
            var state = initial;
            Button btn = null;
            btn = new Button(() =>
            {
                state = !state;
                btn.EnableInClassList("sps-chip--active", state);
                onChanged?.Invoke(state);
            }) { text = text, tooltip = tooltip };
            btn.AddToClassList("sps-chip");
            btn.EnableInClassList("sps-chip--active", state);
            return btn;
        }

        private VisualElement CreateModeCard(string title, string desc, SpsTugBackendMode mode)
        {
            var card = new VisualElement();
            card.AddToClassList("sps-mode-card");

            var t = new Label(title);
            t.AddToClassList("sps-mode-card-title");
            var d = new Label(desc);
            d.AddToClassList("sps-mode-card-desc");

            card.Add(t);
            card.Add(d);
            card.RegisterCallback<ClickEvent>(_ => SetBackendMode(mode));
            return card;
        }

        private VisualElement CreateBoundFloatSlider(
            string label, string tooltip, string propPath,
            float min, float max, Func<float, string> fmt,
            out Slider slider, out Label valueLabel)
        {
            var box = SpsTugUIBind.CreateLabeledSlider(label, tooltip, min, max, fmt, out slider, out valueLabel);
            var capturedLabel = valueLabel;
            slider.RegisterValueChangedCallback(evt =>
            {
                capturedLabel.text = fmt(evt.newValue);
                if (_suppressCallbacks) return;
                ApplyFloatToAll(propPath, evt.newValue);
                if (_previewStretchVal != null) _previewStretchVal.text = FormatPreviewStretch(_previewStretch);
                UpdateDiagrams();
            });
            return box;
        }

        private Toggle CreateBoundToggle(string label, string tooltip, string propPath)
        {
            var tg = new Toggle(label) { tooltip = tooltip };
            tg.RegisterValueChangedCallback(evt =>
            {
                if (_suppressCallbacks) return;
                ApplyBoolToAll(propPath, evt.newValue);
            });
            return tg;
        }

        private static void SetSlider(Slider sl, Label lb, float value, Func<float, string> fmt)
        {
            if (sl != null) sl.SetValueWithoutNotify(value);
            if (lb != null) lb.text = fmt(value);
        }

        private string FormatPreviewStretch(float t)
        {
            var comp = FirstComponent;
            var maxPull = comp != null && comp.geometry != null ? comp.geometry.maxPullDistance : 0.045f;
            var dispMm = Mathf.Max(0f, maxPull * Mathf.Clamp01(t)) * 1000f;
            return T(
                $"{t * 100f:F0}%（约 +{dispMm:F1} mm）",
                $"{t * 100f:F0}%（約 +{dispMm:F1} mm）",
                $"{t * 100f:F0}% (~+{dispMm:F1} mm)",
                $"{t * 100f:F0}% (약 +{dispMm:F1} mm)");
        }

        private static void UpdateBlendShapePickerButton(Button btn, SkinnedMeshRenderer renderer, string shapeName)
        {
            if (btn == null) return;
            btn.RemoveFromClassList("sps-picker-btn--missing");

            if (string.IsNullOrEmpty(shapeName))
            {
                btn.text = T("点击选择形态键... ▾", "シェイプキーを選択... ▾", "Select BlendShape... ▾", "블렌드셰이프 선택... ▾");
                return;
            }

            var mesh = renderer != null ? renderer.sharedMesh : null;
            var exists = mesh == null || mesh.GetBlendShapeIndex(shapeName) >= 0;
            if (!exists)
            {
                btn.AddToClassList("sps-picker-btn--missing");
                btn.text = T($"⚠ {shapeName}（当前网格不存在） ▾", $"⚠ {shapeName}（メッシュに存在しません） ▾", $"⚠ {shapeName} (Missing on mesh) ▾", $"⚠ {shapeName} (메시에 없음) ▾");
            }
            else
            {
                btn.text = $"{shapeName}  ▾";
            }
        }

    }
}
