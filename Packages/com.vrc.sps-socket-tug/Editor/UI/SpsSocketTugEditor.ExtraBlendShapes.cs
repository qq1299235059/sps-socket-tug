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
        // 跟随拉扯的形态键列表（结构不变时零 DOM 重建，滑杆拖动 60fps 顺滑）
        // ==================================================================

        private int ComputeExtraListStructureSig(SpsSocketTugComponent comp)
        {
            unchecked
            {
                var hash = 19;
                hash = hash * 31 + (int)SpsTugL10n.Current;
                hash = hash * 31 + (comp.targetMesh != null ? comp.targetMesh.GetInstanceID() : 0);
                var list = comp.blendShapes != null ? comp.blendShapes.extraBlendShapes : null;
                if (list == null) return hash;
                hash = hash * 31 + list.Count;
                for (var i = 0; i < list.Count; i++)
                {
                    var e = list[i];
                    if (e == null) { hash = hash * 31; continue; }
                    hash = hash * 31 + (e.blendShapeName != null ? e.blendShapeName.GetHashCode() : 0);
                    hash = hash * 31 + (e.scaleWithPull ? 1 : 0);
                    hash = hash * 31 + (e.renderer != null ? e.renderer.GetInstanceID() : 0);
                }
                return hash;
            }
        }

        private void SyncOrRebuildExtraBlendShapeList(SpsSocketTugComponent comp)
        {
            var sig = ComputeExtraListStructureSig(comp);
            var list = comp.blendShapes != null ? comp.blendShapes.extraBlendShapes : null;

            // 结构完全一致时只就地同步数值，绝不销毁正在拖动的滑杆 DOM
            if (sig == _extraListStructureSig && list != null && _extraItemWidgets.Count == list.Count)
            {
                var geo = comp.geometry ?? new SpsTugGeometrySettings();
                var totalSpanMm = Mathf.Max(20f, Mathf.Max(0.02f, geo.GetEffectiveReleaseDepth() - geo.pullStartDepth) * 1000f);

                for (var i = 0; i < list.Count; i++)
                {
                    var e = list[i];
                    var w = _extraItemWidgets[i];
                    if (e == null || w == null) continue;

                    if (Mathf.Abs(w.WeightSlider.value - e.targetWeight) > 1e-3f)
                    {
                        w.WeightSlider.SetValueWithoutNotify(e.targetWeight);
                        w.WeightLabel.text = $"{e.targetWeight:F0}%";
                    }

                    w.ScaleToggle.SetValueWithoutNotify(e.scaleWithPull);
                    w.HoldToggle.SetValueWithoutNotify(e.holdDuringSnapBack);

                    if (w.RangeSlider != null)
                    {
                        var trigMm = Mathf.Max(0f, e.triggerPullDistance * 1000f);
                        var fullMm = Mathf.Max(trigMm, e.fullPullDistance * 1000f);
                        var targetHigh = Mathf.Max(totalSpanMm, fullMm, 60f);
                        if (Mathf.Abs(w.RangeSlider.highLimit - targetHigh) > 0.5f)
                        {
                            w.RangeSlider.highLimit = targetHigh;
                        }
                        var cur = w.RangeSlider.value;
                        if (Mathf.Abs(cur.x - trigMm) > 0.02f || Mathf.Abs(cur.y - fullMm) > 0.02f)
                        {
                            w.RangeSlider.SetValueWithoutNotify(new Vector2(trigMm, fullMm));
                            w.RangeReadout.text = $"{trigMm:F1} ~ {fullMm:F1} mm";
                            w.TrigField.SetValueWithoutNotify((float)Math.Round(trigMm, 1));
                            w.FullField.SetValueWithoutNotify((float)Math.Round(fullMm, 1));
                        }
                    }
                }
                return;
            }

            _extraListStructureSig = sig;
            _extraListContainer.Clear();
            _extraItemWidgets.Clear();

            if (list == null || list.Count == 0)
            {
                return;
            }

            var geom = comp.geometry ?? new SpsTugGeometrySettings();
            var spanMm = Mathf.Max(20f, Mathf.Max(0.02f, geom.GetEffectiveReleaseDepth() - geom.pullStartDepth) * 1000f);

            for (var i = 0; i < list.Count; i++)
            {
                var index = i;
                var entry = list[i] ?? new SpsTugExtraBlendShape();
                var effectiveRenderer = entry.renderer != null ? entry.renderer : comp.targetMesh;
                var widgets = new ExtraItemWidgets();

                var item = new VisualElement();
                item.AddToClassList("sps-list-item");

                var topRow = new VisualElement();
                topRow.AddToClassList("sps-row");
                topRow.style.marginBottom = 6;

                var pickerBtn = new Button(() =>
                {
                    var curComp = FirstComponent;
                    var curList = curComp?.blendShapes?.extraBlendShapes;
                    var curEntry = curList != null && index < curList.Count ? curList[index] : entry;
                    var targetSmr = curEntry != null && curEntry.renderer != null ? curEntry.renderer : curComp?.targetMesh;
                    SpsBlendShapePickerPopup.Show(
                        topRow.worldBound,
                        targetSmr,
                        curEntry != null ? curEntry.blendShapeName : string.Empty,
                        chosen => SetExtraBlendShapeName(index, chosen));
                });
                pickerBtn.AddToClassList("sps-picker-btn");
                UpdateBlendShapePickerButton(pickerBtn, effectiveRenderer, entry.blendShapeName);
                widgets.PickerBtn = pickerBtn;

                var delBtn = new Button(() => RemoveExtraBlendShapeEntry(index))
                {
                    text = "×",
                    tooltip = T("移除", "削除", "Remove", "삭제")
                };
                delBtn.AddToClassList("sps-btn-danger");

                topRow.Add(pickerBtn);
                topRow.Add(delBtn);
                item.Add(topRow);

                var weightRow = SpsTugUIBind.CreateLabeledSlider(
                    T("最大权重", "最大ウェイト", "Max Weight", "최대 가중치"),
                    T("达到满值距离时该形态键的权重", "満値距離に到達した時のシェイプキー重み", "BlendShape weight at full pull distance", "최대 거리에 도달했을 때의 블렌드셰이프 가중치"),
                    0f, 100f, v => $"{v:F0}%",
                    out var slW, out var lbW);
                slW.SetValueWithoutNotify(entry.targetWeight);
                lbW.text = $"{entry.targetWeight:F0}%";
                slW.RegisterValueChangedCallback(evt =>
                {
                    lbW.text = $"{evt.newValue:F0}%";
                    if (!_suppressCallbacks) SetExtraBlendShapeWeight(index, evt.newValue);
                });
                widgets.WeightSlider = slW;
                widgets.WeightLabel = lbW;
                item.Add(weightRow);

                var togglesRow = new VisualElement();
                togglesRow.AddToClassList("sps-row-spread");
                togglesRow.style.marginBottom = 6;

                var scaleToggle = new Toggle(T("随距离渐变", "距離に連動", "Scale with Pull", "거리 비례 변화"))
                {
                    value = entry.scaleWithPull,
                    tooltip = T("开启：在「开始 → 满值」距离之间平滑过渡；关闭：进入牵引即保持最大权重", "ON：開始〜満値距離で滑らかに補間 ／ OFF：開始時に即座に最大", "ON: smoothly ramps between Start and Full pull; OFF: jumps to Max Weight on latch", "켬: 시작~최대 거리 사이 부드럽게 전환 / 끔: 시작 시 즉시 최대치")
                };
                scaleToggle.RegisterValueChangedCallback(evt =>
                {
                    if (!_suppressCallbacks) SetExtraBlendShapeScaleWithPull(index, evt.newValue);
                });
                widgets.ScaleToggle = scaleToggle;

                var holdToggle = new Toggle(T("弹回时保持", "弾き中も保持", "Hold on Snap", "반동 중 유지"))
                {
                    value = entry.holdDuringSnapBack
                };
                holdToggle.RegisterValueChangedCallback(evt =>
                {
                    if (!_suppressCallbacks) SetExtraBlendShapeHold(index, evt.newValue);
                });
                widgets.HoldToggle = holdToggle;

                togglesRow.Add(scaleToggle);
                togglesRow.Add(holdToggle);
                item.Add(togglesRow);

                if (entry.scaleWithPull)
                {
                    var trigMm = Mathf.Max(0f, entry.triggerPullDistance * 1000f);
                    var fullMm = Mathf.Max(trigMm, entry.fullPullDistance * 1000f);
                    var sliderHighLimit = Mathf.Max(spanMm, fullMm, 60f);

                    var rangeBox = new VisualElement();
                    rangeBox.style.marginBottom = 6;

                    var rangeHeader = new VisualElement();
                    rangeHeader.AddToClassList("sps-slider-header");
                    var rangeTitle = new Label(T("生效拉出距离", "有効引き距離", "Active Pull Range", "적용 당김 구간"));
                    rangeTitle.AddToClassList("sps-slider-label");
                    var rangeReadout = new Label($"{trigMm:F1} ~ {fullMm:F1} mm");
                    rangeReadout.AddToClassList("sps-slider-value");
                    rangeHeader.Add(rangeTitle);
                    rangeHeader.Add(rangeReadout);
                    rangeBox.Add(rangeHeader);

                    var mmSlider = new MinMaxSlider(trigMm, fullMm, 0f, sliderHighLimit);
                    mmSlider.tooltip = T("左端：开始触发的拉出距离（mm）；右端：达到最大权重的拉出距离（mm）", "左端：開始距離（mm）／ 右端：最大到達距離（mm）", "Left: start distance (mm); Right: full weight distance (mm)", "왼쪽: 시작 거리(mm) / 오른쪽: 최대 도달 거리(mm)");
                    mmSlider.AddToClassList("sps-slider-control");
                    rangeBox.Add(mmSlider);

                    var numRow = new VisualElement();
                    numRow.AddToClassList("sps-row-spread");
                    numRow.style.marginTop = 3;

                    var trigField = new FloatField(T("开始(mm)", "開始(mm)", "Start(mm)", "시작(mm)")) { value = (float)Math.Round(trigMm, 1) };
                    trigField.style.width = 114;
                    var fullField = new FloatField(T("满值(mm)", "最大(mm)", "Full(mm)", "최대(mm)")) { value = (float)Math.Round(fullMm, 1) };
                    fullField.style.width = 114;

                    mmSlider.RegisterValueChangedCallback(evt =>
                    {
                        var lo = Mathf.Max(0f, evt.newValue.x);
                        var hi = Mathf.Max(lo, evt.newValue.y);
                        rangeReadout.text = $"{lo:F1} ~ {hi:F1} mm";
                        trigField.SetValueWithoutNotify((float)Math.Round(lo, 1));
                        fullField.SetValueWithoutNotify((float)Math.Round(hi, 1));
                        if (!_suppressCallbacks) SetExtraBlendShapePullRange(index, lo * 0.001f, hi * 0.001f);
                    });

                    trigField.RegisterValueChangedCallback(evt =>
                    {
                        var lo = Mathf.Max(0f, evt.newValue);
                        var hi = Mathf.Max(lo, fullField.value);
                        fullField.SetValueWithoutNotify((float)Math.Round(hi, 1));
                        if (hi > mmSlider.highLimit) mmSlider.highLimit = hi;
                        mmSlider.SetValueWithoutNotify(new Vector2(lo, hi));
                        rangeReadout.text = $"{lo:F1} ~ {hi:F1} mm";
                        if (!_suppressCallbacks) SetExtraBlendShapePullRange(index, lo * 0.001f, hi * 0.001f);
                    });

                    fullField.RegisterValueChangedCallback(evt =>
                    {
                        var hi = Mathf.Max(0f, evt.newValue);
                        var lo = Mathf.Min(trigField.value, hi);
                        trigField.SetValueWithoutNotify((float)Math.Round(lo, 1));
                        if (hi > mmSlider.highLimit) mmSlider.highLimit = hi;
                        mmSlider.SetValueWithoutNotify(new Vector2(lo, hi));
                        rangeReadout.text = $"{lo:F1} ~ {hi:F1} mm";
                        if (!_suppressCallbacks) SetExtraBlendShapePullRange(index, lo * 0.001f, hi * 0.001f);
                    });

                    widgets.RangeSlider = mmSlider;
                    widgets.RangeReadout = rangeReadout;
                    widgets.TrigField = trigField;
                    widgets.FullField = fullField;

                    numRow.Add(trigField);
                    numRow.Add(fullField);
                    rangeBox.Add(numRow);
                    item.Add(rangeBox);
                }

                var bottomRow = new VisualElement();
                bottomRow.AddToClassList("sps-row-spread");
                var smrLbl = new Label(T("目标网格", "対象メッシュ", "Target Mesh", "대상 메시"));
                smrLbl.AddToClassList("sps-slot-meta");

                var smrField = new ObjectField { objectType = typeof(SkinnedMeshRenderer), allowSceneObjects = true, value = entry.renderer };
                smrField.tooltip = T("留空则默认使用主皮肤网格", "空欄時はメインメッシュを使用", "Leave blank to use main Target Mesh", "비워두면 메인 메시를 사용합니다");
                smrField.style.width = 155;
                smrField.RegisterValueChangedCallback(evt =>
                {
                    if (!_suppressCallbacks) SetExtraBlendShapeRenderer(index, evt.newValue as SkinnedMeshRenderer);
                });
                widgets.RendererField = smrField;

                bottomRow.Add(smrLbl);
                bottomRow.Add(smrField);
                item.Add(bottomRow);

                _extraItemWidgets.Add(widgets);
                _extraListContainer.Add(item);
            }
        }

        private void UpdateDiagrams()
        {
            var comp = FirstComponent;
            if (comp == null) return;

            var geo = comp.geometry ?? new SpsTugGeometrySettings();
            var dyn = comp.dynamics ?? new SpsTugDynamicsSettings();

            _lifecycleDiagram?.UpdateValues(
                geo.latchEnterDepth,
                geo.pullStartDepth,
                geo.GetEffectiveReleaseDepth(),
                false,
                -0.02f,
                _previewStretch);

            _curvesDiagram?.UpdateValues(
                geo.falloffPower,
                geo.rimPinchStrength,
                dyn.snapBackDuration,
                dyn.snapOvershootBounce);
        }

        private void SyncPreviewFlags()
        {
            _chipHeatmap?.EnableInClassList("sps-chip--active", _showHeatmap);
            _chipDeform?.EnableInClassList("sps-chip--active", _showDeformation);
            _chipSubdiv?.EnableInClassList("sps-chip--active", _showSubdivided);
            _chipAxis?.EnableInClassList("sps-chip--active", _showAxisMarkers);

            if (_preview != null)
            {
                var subdivChanged = _preview.ShowSubdividedMesh != _showSubdivided;
                _preview.Stretch = _previewStretch;
                _preview.ShowHeatmap = _showHeatmap;
                _preview.ShowDeformation = _showDeformation;
                _preview.ShowSubdividedMesh = _showSubdivided;
                _preview.ShowAxisMarkers = _showAxisMarkers;
                if (subdivChanged) _preview.Invalidate();
            }

            SceneView.RepaintAll();
        }

        private void RefreshPreviewStatusOnly()
        {
            if (_previewStatusLabel == null) return;

            if (Application.isPlaying)
            {
                _previewStatusLabel.text = T(
                    "Play Mode 运行中，编辑期预览已自动暂停。",
                    "Play Mode 中は編集プレビューを一時停止しています。",
                    "Editor preview paused during Play Mode.",
                    "Play Mode 실행 중에는 미리보기가 일시 중지됩니다.");
                return;
            }

            if (_preview == null)
            {
                _previewStatusLabel.text = T("预览未初始化。", "プレビュー未初期化。", "Preview not initialized.", "미리보기가 초기화되지 않았습니다.");
                return;
            }

            if (!string.IsNullOrEmpty(_preview.StatusMessage))
            {
                _previewStatusLabel.text = T("预览状态：", "プレビュー状態：", "Preview: ", "미리보기 상태: ") + _preview.StatusMessage;
                return;
            }

            if (_showSubdivided && !string.IsNullOrEmpty(_preview.SubdivPreviewSummary))
            {
                _previewStatusLabel.text = _preview.SubdivPreviewSummary;
                return;
            }

            _previewStatusLabel.text = _preview.AffectedVertexCount > 0
                ? T(
                    $"实时就绪：材质槽 [{_preview.ActiveSubmeshIndex}] · 遮罩影响 {_preview.AffectedVertexCount:N0} 个顶点（拖动滑杆实时形变）",
                    $"準備完了：スロット [{_preview.ActiveSubmeshIndex}] · 対象 {_preview.AffectedVertexCount:N0} 頂点",
                    $"Live: Submesh [{_preview.ActiveSubmeshIndex}] · {_preview.AffectedVertexCount:N0} affected vertices",
                    $"실시간 준비됨: 슬롯 [{_preview.ActiveSubmeshIndex}] · 영향 정점 {_preview.AffectedVertexCount:N0}개")
                : T(
                    "在 Scene 视图中可查看 Socket 位置与实时形变线框。",
                    "Scene ビューで Socket 位置とリアルタイム変形を確認できます。",
                    "Inspect Socket position and live deformation wireframe in Scene View.",
                    "Scene 뷰에서 소켓 위치와 실시간 변형 와이어프레임을 확인할 수 있습니다.");
        }

    }
}
