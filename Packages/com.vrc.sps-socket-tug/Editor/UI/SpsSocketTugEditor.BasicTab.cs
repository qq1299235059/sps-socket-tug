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
        // Tab 0: 基础设置 + 模型预设导入导出 + Scene 实时预览
        // ==================================================================

        private VisualElement BuildSetupAndPreviewTab()
        {
            var page = new VisualElement();

            // ---- 卡片 1：基础绑定 ----
            var card = CreateCard(T("基础绑定", "基本バインド", "Core Bindings", "기본 연결"));

            // ① Socket
            var sockBlock = new VisualElement();
            sockBlock.AddToClassList("sps-slot-block");
            sockBlock.Add(CreateSlotHeader(T("① SPS 插槽", "① SPS ソケット", "① SPS Socket", "① SPS 소켓"), string.Empty));

            var sockRow = new VisualElement();
            sockRow.AddToClassList("sps-row");
            _socketField = new ObjectField { objectType = typeof(GameObject), allowSceneObjects = true };
            _socketField.AddToClassList("sps-flex-1");
            _socketField.RegisterValueChangedCallback(evt =>
            {
                if (_suppressCallbacks) return;
                ApplyObjectRefToAll("targetSpsSocket", evt.newValue);
            });

            var pickSocketBtn = new Button(() => ShowSocketMenu(FirstComponent))
            {
                text = T("选择 ▾", "選択 ▾", "Pick ▾", "선택 ▾"),
                tooltip = T("从当前 Avatar 中选择 VRCFury SPS Socket", "アバター内の VRCFury SPS Socket を選択", "Pick a VRCFury SPS Socket from this avatar", "아바타에서 VRCFury SPS 소켓 선택")
            };
            pickSocketBtn.AddToClassList("sps-btn");

            var focusBtn = new Button(() => FocusSocket(FirstComponent))
            {
                text = T("定位", "フォーカス", "Focus", "포커스"),
                tooltip = T("在 Scene 视图中聚焦到当前插槽", "Scene ビューでソケットにフォーカス", "Focus Scene View on the target socket", "Scene 뷰에서 현재 소켓으로 이동")
            };
            focusBtn.AddToClassList("sps-btn");

            sockRow.Add(_socketField);
            sockRow.Add(pickSocketBtn);
            sockRow.Add(focusBtn);
            sockBlock.Add(sockRow);
            card.Add(sockBlock);

            // ② Target Mesh + 内联材质槽
            var meshBlock = new VisualElement();
            meshBlock.AddToClassList("sps-slot-block");
            var meshHeader = CreateSlotHeader(T("② 皮肤网格", "② スキンメッシュ", "② Target Mesh", "② 대상 메시"), string.Empty, out _meshMetaLabel);
            meshBlock.Add(meshHeader);

            var meshRow = new VisualElement();
            meshRow.AddToClassList("sps-row");
            _meshField = new ObjectField { objectType = typeof(SkinnedMeshRenderer), allowSceneObjects = true };
            _meshField.AddToClassList("sps-flex-1");
            _meshField.RegisterValueChangedCallback(evt =>
            {
                if (_suppressCallbacks) return;
                ApplyObjectRefToAll("targetMesh", evt.newValue);
            });

            var autoBodyBtn = new Button(AutoLocateBody)
            {
                text = T("自动找 Body", "Body 自動検索", "Auto Body", "Body 자동 찾기"),
                tooltip = T("自动查找 Avatar 的身体蒙皮网格", "アバターの Body メッシュを自動検出", "Automatically locate the avatar's Body mesh", "아바타의 Body 메시를 자동으로 찾습니다")
            };
            autoBodyBtn.AddToClassList("sps-btn");

            meshRow.Add(_meshField);
            meshRow.Add(autoBodyBtn);
            meshBlock.Add(meshRow);

            // 内联 Submesh 选择（仅多材质槽网格显示）
            _submeshRow = new VisualElement();
            _submeshRow.style.marginTop = 6;
            var subHeader = new VisualElement();
            subHeader.AddToClassList("sps-row-spread");
            var subLbl = new Label(T("作用材质槽", "対象マテリアル枠", "Target Submesh", "대상 머티리얼 슬롯"));
            subLbl.AddToClassList("sps-slot-meta");

            var subSeg = new VisualElement();
            subSeg.AddToClassList("sps-seg-group");
            subSeg.style.width = 112;
            _submeshAutoBtn = new Button(() => SetSubmeshAuto(true)) { text = T("自动", "自動", "Auto", "자동") };
            _submeshAutoBtn.AddToClassList("sps-seg-btn");
            _submeshManualBtn = new Button(() => SetSubmeshAuto(false)) { text = T("手动", "手動", "Manual", "수동") };
            _submeshManualBtn.AddToClassList("sps-seg-btn");
            subSeg.Add(_submeshAutoBtn);
            subSeg.Add(_submeshManualBtn);
            subHeader.Add(subLbl);
            subHeader.Add(subSeg);
            _submeshRow.Add(subHeader);

            _submeshDropdown = new DropdownField();
            _submeshDropdown.style.marginTop = 4;
            _submeshDropdown.RegisterValueChangedCallback(_ =>
            {
                if (_suppressCallbacks) return;
                var idx = _submeshDropdown.index;
                if (idx >= 0)
                {
                    ApplyIntToAll("tessellation.manualSubmeshIndex", idx);
                }
            });
            _submeshRow.Add(_submeshDropdown);
            meshBlock.Add(_submeshRow);
            card.Add(meshBlock);

            // ③ Stretch Mask + 缩略图预览
            var maskBlock = new VisualElement();
            maskBlock.AddToClassList("sps-slot-block");
            maskBlock.Add(CreateSlotHeader(T("③ 牵引区域遮罩", "③ 牽引エリアマスク", "③ Stretch Mask", "③ 견인 영역 마스크"), string.Empty, out _maskMetaLabel));

            var maskRow = new VisualElement();
            maskRow.AddToClassList("sps-mask-row");

            _maskThumb = new MaskChannelPreviewElement(false);
            maskRow.Add(_maskThumb);

            var maskRight = new VisualElement();
            maskRight.AddToClassList("sps-flex-1");

            _maskField = new ObjectField { objectType = typeof(Texture2D), allowSceneObjects = false };
            _maskField.RegisterValueChangedCallback(evt =>
            {
                if (_suppressCallbacks) return;
                ApplyObjectRefToAll("stretchMask", evt.newValue);
            });
            maskRight.Add(_maskField);

            var maskTools = new VisualElement();
            maskTools.AddToClassList("sps-row");
            maskTools.style.marginTop = 6;

            _maskChanSeg = new VisualElement();
            _maskChanSeg.AddToClassList("sps-seg-group");
            _maskChanSeg.style.flexGrow = 1;
            string[] chanLabels = { T("综合", "全て", "All", "전체"), "R", "G", "B" };
            for (var i = 0; i < 4; i++)
            {
                var view = (MaskChannelPreviewElement.ChannelView)i;
                var btn = new Button(() => SetMaskChannelView(view)) { text = chanLabels[i] };
                btn.AddToClassList("sps-seg-btn");
                _maskChanBtns[i] = btn;
                _maskChanSeg.Add(btn);
            }

            maskTools.Add(_maskChanSeg);
            maskRight.Add(maskTools);

            maskRow.Add(maskRight);
            maskBlock.Add(maskRow);
            card.Add(maskBlock);

            // 底部自动填充
            var autoFillBtn = new Button(AutoFillFromThisObject)
            {
                text = T("自动填充插槽与网格", "ソケットとメッシュを自動入力", "Auto-Fill Socket & Mesh", "소켓 및 메시 자동 채우기"),
                tooltip = T("自动匹配物体层级中的 SPS Socket 与 Body 蒙皮网格", "階層内の SPS Socket と Body メッシュを自動で割り当て", "Automatically assign SPS Socket and Body mesh from hierarchy", "계층에서 SPS 소켓과 Body 메시를 자동으로 연결")
            };
            autoFillBtn.AddToClassList("sps-btn");
            autoFillBtn.style.marginLeft = 0;
            autoFillBtn.style.height = 24;
            card.Add(autoFillBtn);

            page.Add(card);

            // ---- 卡片 2：模型预设导出与导入 ----
            var presetCard = CreateCard(T("模型预设（导出 / 导入）", "モデルプリセット（出力 / 読込）", "Model Preset (Export / Import)", "모델 프리셋 (내보내기 / 가져오기)"));
            var ioRow = new VisualElement();
            ioRow.AddToClassList("sps-row");

            var exportPresetBtn = new Button(() => SpsTugPresetUtil.ExportWithDialog(FirstComponent))
            {
                text = T("导出预设 (.spstug)...", "出力 (.spstug)...", "Export (.spstug)...", "내보내기 (.spstug)..."),
                tooltip = T("将当前全部参数与遮罩贴图无损打包为单个 .spstug 文件，方便分发给其他用户或模型", "全設定とマスク画像を無劣化で 1 つの .spstug ファイルに書き出します", "Bundle all settings and lossless mask PNG into one portable .spstug file", "모든 설정과 마스크 이미지를 무손실 .spstug 파일로 저장합니다")
            };
            exportPresetBtn.AddToClassList("sps-btn");
            exportPresetBtn.style.marginLeft = 0;
            exportPresetBtn.style.flexGrow = 1;

            var importPresetBtn = new Button(RunImportPreset)
            {
                text = T("导入预设 (.spstug)...", "読込 (.spstug)...", "Import (.spstug)...", "가져오기 (.spstug)..."),
                tooltip = T("导入他人的 .spstug 预设文件，自动解包遮罩并应用全部参数（支持 Ctrl+Z 撤销）", ".spstug プリセットを読み込み、マスク展開と設定適用を行います（Ctrl+Z対応）", "Import a .spstug preset, unpack its mask, and apply all settings (Undo supported)", ".spstug 프리셋을 불러와 마스크와 모든 설정을 적용합니다 (Ctrl+Z 지원)")
            };
            importPresetBtn.AddToClassList("sps-btn");
            importPresetBtn.style.flexGrow = 1;

            ioRow.Add(exportPresetBtn);
            ioRow.Add(importPresetBtn);
            presetCard.Add(ioRow);

            page.Add(presetCard);

            // ---- 卡片 3：Scene 实时预览 ----
            var prevCard = CreateCard(T("Scene 实时预览", "Scene リアルタイムプレビュー", "Scene Live Preview", "Scene 실시간 미리보기"));

            prevCard.Add(SpsTugUIBind.CreateLabeledSlider(
                T("预览牵引进度", "プレビュー牽引度", "Preview Stretch", "미리보기 견인도"),
                T("拖动滑杆在 Scene 视图实时预览牵引形变、细分网格与联动形态键（不修改资产）", "スライダーで Scene 上の変形・細分化・連動シェイプキーを非破壊プレビュー", "Drag to preview stretch, subdivision, and linked BlendShapes live in Scene View", "슬라이더로 Scene 뷰에서 변형, 세분화, 연동 블렌드셰이프를 실시간 미리보기"),
                0f, 1f,
                v => FormatPreviewStretch(v),
                out _previewStretchSlider,
                out _previewStretchVal));

            _previewStretchSlider.SetValueWithoutNotify(_previewStretch);
            _previewStretchSlider.RegisterValueChangedCallback(evt =>
            {
                _previewStretch = evt.newValue;
                SessionState.SetFloat(StretchPrefKey, _previewStretch);
                _previewStretchVal.text = FormatPreviewStretch(_previewStretch);
                if (_preview != null) _preview.Stretch = _previewStretch;
                UpdateDiagrams();
                SceneView.RepaintAll();
            });

            // 快捷牵引档位
            var quickStretchRow = new VisualElement();
            quickStretchRow.AddToClassList("sps-row");
            quickStretchRow.style.marginBottom = 8;
            quickStretchRow.Add(CreateStretchPresetBtn(T("0% 静止", "0% 静止", "0% Rest", "0% 정지"), 0f));
            quickStretchRow.Add(CreateStretchPresetBtn(T("50% 半程", "50% 半分", "50% Half", "50% 절반"), 0.5f));
            quickStretchRow.Add(CreateStretchPresetBtn(T("100% 满程", "100% 最大", "100% Full", "100% 최대"), 1f));
            prevCard.Add(quickStretchRow);

            // 预览图层切换 Chips
            var chips = new VisualElement();
            chips.AddToClassList("sps-action-row");
            chips.style.marginTop = 0;

            _chipHeatmap = CreateToggleChip(
                T("热力图", "ヒートマップ", "Heatmap", "히트맵"),
                T("在模型上显示遮罩权重分布（红=牵引 蓝=细分）", "マスク重み分布を表示（赤=牽引 青=細分化）", "Overlay mask weights on mesh (Red=Stretch, Blue=Tess)", "메시에 마스크 가중치 표시 (빨강=견인, 파랑=세분화)"),
                _showHeatmap, v =>
                {
                    _showHeatmap = v;
                    SessionState.SetBool(HeatPrefKey, v);
                    SyncPreviewFlags();
                });
            _chipDeform = CreateToggleChip(
                T("变形线框", "変形ワイヤー", "Deform Wire", "변형 와이어"),
                T("绘制与最终导出效果一致的拉出变形线框", "ビルド後と同一計算の変形ワイヤーフレームを表示", "Draw real-time deformed wireframe matching final build", "최종 빌드와 동일한 변형 와이어프레임 표시"),
                _showDeformation, v =>
                {
                    _showDeformation = v;
                    SessionState.SetBool(DeformPrefKey, v);
                    SyncPreviewFlags();
                });
            _chipSubdiv = CreateToggleChip(
                T("细分网格", "細分化メッシュ", "Subdivided", "세분화 메시"),
                T("按当前细分设置显示加密后的线框结果", "現在の細分化設定で高密度化したワイヤーを表示", "Preview subdivided wireframe topology", "현재 세분화 설정으로 분할된 와이어프레임 표시"),
                _showSubdivided, v =>
                {
                    _showSubdivided = v;
                    SessionState.SetBool(SubdivPrefKey, v);
                    SyncPreviewFlags();
                    RefreshPreviewStatusOnly();
                });
            _chipAxis = CreateToggleChip(
                T("距离标尺", "深度ガイド", "Axis Ruler", "거리 눈금"),
                T("显示激活 / 预张开 / 起拉 / 极限的 3D 刻度", "ラッチ / プリ開 / 開始 / 限界の 3D マーカーを表示", "Show 3D depth rings for latch, start, and snap limit", "래치 / 사전개방 / 시작 / 한계 3D 링 표시"),
                _showAxisMarkers, v =>
                {
                    _showAxisMarkers = v;
                    SessionState.SetBool(AxisPrefKey, v);
                    SyncPreviewFlags();
                });

            chips.Add(_chipHeatmap);
            chips.Add(_chipDeform);
            chips.Add(_chipSubdiv);
            chips.Add(_chipAxis);
            prevCard.Add(chips);

            _previewStatusLabel = new Label();
            _previewStatusLabel.AddToClassList("sps-hint-badge");
            prevCard.Add(_previewStatusLabel);

            var refreshPrevBtn = new Button(() =>
            {
                if (_preview != null) _preview.Invalidate();
                SceneView.RepaintAll();
                RefreshPreviewStatusOnly();
            }) { text = T("刷新预览", "プレビュー更新", "Refresh Preview", "미리보기 새로고침") };
            refreshPrevBtn.AddToClassList("sps-btn");
            refreshPrevBtn.style.marginLeft = 0;
            refreshPrevBtn.style.marginTop = 8;
            prevCard.Add(refreshPrevBtn);

            page.Add(prevCard);
            return page;
        }

    }
}
