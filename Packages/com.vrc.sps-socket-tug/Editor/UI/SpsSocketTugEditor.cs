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
    /// <summary>
    /// SPS Socket Tug v1.1 现代化 UI Toolkit 自定义 Inspector（支持中 / 日 / 英 / 韩四语言）。
    /// 分层清晰：顶部状态横幅与语言切换 → 四大功能页签（基础设置 / 拉扯设置 / 菜单与适配 / 变形模式），
    /// 结合 Painter2D 实时曲线图解、真数学 Scene 细分预览与无重建极速滑杆响应。
    /// </summary>
    [CustomEditor(typeof(SpsSocketTugComponent))]
    [CanEditMultipleObjects]
    public sealed class SpsSocketTugEditor : UnityEditor.Editor
    {
        private const string TabPrefKey = "SpsTug_InspectorTab";
        private const string StretchPrefKey = "SpsTug_PreviewStretch";
        private const string HeatPrefKey = "SpsTug_PreviewHeat";
        private const string DeformPrefKey = "SpsTug_PreviewDeform";
        private const string SubdivPrefKey = "SpsTug_PreviewSubdiv";
        private const string AxisPrefKey = "SpsTug_PreviewAxis";
        private const string FoldDiagramsPrefKey = "SpsTug_Fold_Diagrams";
        private const string FoldGeoPrefKey = "SpsTug_Fold_Geo";
        private const string FoldExtraPrefKey = "SpsTug_Fold_Extra";
        private const string FoldDynPrefKey = "SpsTug_Fold_Dyn";
        private const string FoldAdvPrefKey = "SpsTug_Fold_Adv";

        private static string T(string zh, string ja, string en, string ko) => SpsTugL10n.T(zh, ja, en, ko);

        private int _activeTab;
        private float _previewStretch = 0.65f;
        private bool _showHeatmap = true;
        private bool _showDeformation = true;
        private bool _showSubdivided;
        private bool _showAxisMarkers = true;
        private MaskChannelPreviewElement.ChannelView _maskChannelView = MaskChannelPreviewElement.ChannelView.All;

        private SpsTugScenePreview _preview;
        private bool _suppressCallbacks;
        private bool _skipNextTrackInvalidate;

        // 根与动态刷新引用
        private VisualElement _root;
        private Label _statusPill;
        private Label _heroSub;
        private readonly Button[] _langButtons = new Button[4];
        private VisualElement _alertBox;
        private Label _alertText;
        private VisualElement _alertActions;

        private readonly Button[] _tabButtons = new Button[4];
        private readonly VisualElement[] _tabPages = new VisualElement[4];

        // Tab 0: 基础设置 & 预览
        private ObjectField _socketField;
        private ObjectField _meshField;
        private ObjectField _maskField;
        private Label _meshMetaLabel;
        private VisualElement _submeshRow;
        private Button _submeshAutoBtn;
        private Button _submeshManualBtn;
        private DropdownField _submeshDropdown;
        private MaskChannelPreviewElement _maskThumb;
        private VisualElement _maskChanSeg;
        private readonly Button[] _maskChanBtns = new Button[4];
        private Label _maskMetaLabel;

        private Slider _previewStretchSlider;
        private Label _previewStretchVal;
        private Button _chipHeatmap;
        private Button _chipDeform;
        private Button _chipSubdiv;
        private Button _chipAxis;
        private Label _previewStatusLabel;

        // Tab 1: 牵引设置
        private PullLifecycleDiagram _lifecycleDiagram;
        private CurveAndBounceDiagram _curvesDiagram;
        private Slider _slMaxPull, _slSnapRelease, _slPullStart, _slLatchEnter, _slFalloff;
        private Label _lbMaxPull, _lbSnapRelease, _lbPullStart, _lbLatchEnter, _lbFalloff;
        private Toggle _tgInternalDrag;
        private VisualElement _internalDragGroup;
        private Slider _slInternalDragStrength, _slInternalDragVel, _slInternalDragBlend, _slInternalDragRelease;
        private Label _lbInternalDragStrength, _lbInternalDragVel, _lbInternalDragBlend, _lbInternalDragRelease;
        private Toggle _tgVelocityFriction;
        private VisualElement _velocityGroup;
        private Slider _slPushIn, _slVelBoost, _slVelSmooth, _slSnapDur, _slSnapBounce;
        private Label _lbPushIn, _lbVelBoost, _lbVelSmooth, _lbSnapDur, _lbSnapBounce;
        private Toggle _tgScaleByRadius, _tgAutoPolarity, _tgInvertAxis, _tgOverrideAxis;
        private VisualElement _refRadiusRow;
        private Slider _slRefRadius;
        private Label _lbRefRadius;
        private VisualElement _overrideAxisGroup;
        private Vector3Field _vfOriginOffset, _vfOutwardAxis;

        // 联动形态键列表（结构缓存，拖动滑杆时零 DOM 重建）
        private VisualElement _extraListContainer;
        private int _extraListStructureSig = int.MinValue;
        private readonly List<ExtraItemWidgets> _extraItemWidgets = new List<ExtraItemWidgets>();

        private sealed class ExtraItemWidgets
        {
            public Button PickerBtn;
            public Slider WeightSlider;
            public Label WeightLabel;
            public Toggle ScaleToggle;
            public Toggle HoldToggle;
            public MinMaxSlider RangeSlider;
            public Label RangeReadout;
            public FloatField TrigField;
            public FloatField FullField;
            public ObjectField RendererField;
        }

        // Tab 2: 菜单与适配
        private Toggle _tgSystemToggle, _tgSystemDefaultOn;
        private VisualElement _systemToggleBody;
        private TextField _tfMenuFolder, _tfToggleParam, _tfWrapParam, _tfManualParam, _tfManualResetParam;
        private ObjectField _ofMenuInstallTarget;
        private Toggle _tgManualWheel;
        private VisualElement _manualWheelBody;
        private Toggle _tgWrapWheel;
        private VisualElement _wrapWheelBody;
        private Button _preTugPickerBtn;
        private Slider _slWheelDefault, _slWrapWheelMax;
        private Label _lbWheelDefault, _lbWrapWheelMax;

        // Tab 3: 变形模式
        private readonly VisualElement[] _modeCards = new VisualElement[4];
        private Toggle _tgAutoAggressive;
        private Label _backendInfoBanner;
        private VisualElement _pathBCard;
        private readonly Button[] _subdivLevelBtns = new Button[4];
        private Button _preSubdivNowBtn;
        private Button _restoreOrigMeshBtn;
        private Label _pathBSubdivNote;
        private VisualElement _pathACard;
        private Slider _slMaxTess, _slPhong;
        private Label _lbMaxTess, _lbPhong;
        private Toggle _tgSyncOutline, _tgSyncShadow;
        private VisualElement _pathCCard;
        private Slider _slPbPull, _slPbSpring, _slPbStiff, _slPbImmobile, _slMaxTilt;
        private Label _lbPbPull, _lbPbSpring, _lbPbStiff, _lbPbImmobile, _lbMaxTilt;
        private Toggle _tgFourWayTilt;
        private VisualElement _tiltAngleWrap;
        private Button _maskSingleBtn;
        private Button _maskRgbaBtn;
        private Label _maskModeDesc;

        private SpsSocketTugComponent FirstComponent =>
            targets != null && targets.Length > 0 ? targets[0] as SpsSocketTugComponent : null;

        private void OnEnable()
        {
            _activeTab = Mathf.Clamp(SessionState.GetInt(TabPrefKey, 0), 0, 3);
            _previewStretch = Mathf.Clamp01(SessionState.GetFloat(StretchPrefKey, 0.65f));
            _showHeatmap = SessionState.GetBool(HeatPrefKey, true);
            _showDeformation = SessionState.GetBool(DeformPrefKey, true);
            _showSubdivided = SessionState.GetBool(SubdivPrefKey, false);
            _showAxisMarkers = SessionState.GetBool(AxisPrefKey, true);

            SpsTugL10n.LanguageChanged += OnLanguageChanged;

            if (Application.isPlaying) return;

            try
            {
                _preview = new SpsTugScenePreview(FirstComponent)
                {
                    Stretch = _previewStretch,
                    ShowHeatmap = _showHeatmap,
                    ShowDeformation = _showDeformation,
                    ShowSubdividedMesh = _showSubdivided,
                    ShowAxisMarkers = _showAxisMarkers
                };
            }
            catch (Exception e)
            {
                _preview = null;
                Debug.LogWarning("[SPS Socket Tug] Scene preview init failed: " + e.Message);
            }
        }

        private void OnDisable()
        {
            SpsTugL10n.LanguageChanged -= OnLanguageChanged;
            if (_preview != null)
            {
                _preview.Dispose();
                _preview = null;
            }
        }

        private void OnLanguageChanged()
        {
            if (_root == null) return;
            RebuildRootContent();
            SceneView.RepaintAll();
        }

        public override VisualElement CreateInspectorGUI()
        {
            _root = new VisualElement();
            _root.AddToClassList("sps-root");
            SpsTugUIBind.ApplyTheme(_root);

            RebuildRootContent();

            // 监听 Undo / 外部修改（滑杆连续拖动会跳过冗余全量重建以保持 60fps）
            _root.TrackSerializedObjectValue(serializedObject, _ =>
            {
                if (_skipNextTrackInvalidate)
                {
                    _skipNextTrackInvalidate = false;
                    return;
                }
                RefreshAllFromComponent();
                if (_preview != null) _preview.Invalidate();
                SceneView.RepaintAll();
            });

            // 定期同步场景预览统计（首次渲染后更新面数/提示）
            _root.schedule.Execute(RefreshPreviewStatusOnly).Every(350);

            return _root;
        }

        private void RebuildRootContent()
        {
            _root.Clear();
            SpsTugUIBind.ApplyLanguageFont(_root);
            _extraListStructureSig = int.MinValue;
            _extraItemWidgets.Clear();

            BuildHeroHeader(_root);
            BuildAlertStrip(_root);
            BuildTabBar(_root);

            _tabPages[0] = BuildSetupAndPreviewTab();
            _tabPages[1] = BuildFeelCurveTab();
            _tabPages[2] = BuildWrapBlendShapesTab();
            _tabPages[3] = BuildBackendTab();

            for (var i = 0; i < _tabPages.Length; i++)
            {
                _root.Add(_tabPages[i]);
            }

            SwitchTab(_activeTab);
            RefreshAllFromComponent();
        }

        // ==================================================================
        // 顶部 Hero 状态横幅、语言切换条 & 紧凑诊断提示条
        // ==================================================================

        private void BuildHeroHeader(VisualElement parent)
        {
            var hero = new VisualElement();
            hero.AddToClassList("sps-hero");

            var top = new VisualElement();
            top.AddToClassList("sps-hero-top");

            var titleGroup = new VisualElement();
            titleGroup.AddToClassList("sps-hero-title-group");

            var title = new Label("SPS Socket Tug");
            title.AddToClassList("sps-hero-title");
            var ver = new Label("v1.3");
            ver.AddToClassList("sps-version-pill");
            titleGroup.Add(title);
            titleGroup.Add(ver);

            _statusPill = new Label(T("● 检查中", "● 確認中", "● Checking", "● 확인 중"));
            _statusPill.AddToClassList("sps-status-pill");

            top.Add(titleGroup);
            top.Add(_statusPill);

            var bottom = new VisualElement();
            bottom.AddToClassList("sps-hero-bottom");

            _heroSub = new Label();
            _heroSub.AddToClassList("sps-hero-sub");

            var langBar = new VisualElement();
            langBar.AddToClassList("sps-lang-bar");
            string[] langLabels = { "中", "日", "EN", "한" };
            string[] langTips = { "简体中文", "日本語", "English", "한국어" };
            for (var i = 0; i < 4; i++)
            {
                var lang = (SpsTugLanguage)i;
                var btn = new Button(() => SpsTugL10n.Current = lang)
                {
                    text = langLabels[i],
                    tooltip = langTips[i]
                };
                btn.AddToClassList("sps-lang-btn");
                btn.EnableInClassList("sps-lang-btn--active", SpsTugL10n.Current == lang);
                _langButtons[i] = btn;
                langBar.Add(btn);
            }

            bottom.Add(_heroSub);
            bottom.Add(langBar);

            hero.Add(top);
            hero.Add(bottom);
            parent.Add(hero);
        }

        private void BuildAlertStrip(VisualElement parent)
        {
            _alertBox = new VisualElement();
            _alertBox.AddToClassList("sps-alert");
            _alertBox.AddToClassList("sps-hidden");

            _alertText = new Label();
            _alertText.AddToClassList("sps-alert-text");

            _alertActions = new VisualElement();
            _alertActions.AddToClassList("sps-action-row");

            _alertBox.Add(_alertText);
            _alertBox.Add(_alertActions);
            parent.Add(_alertBox);
        }

        private void BuildTabBar(VisualElement parent)
        {
            var bar = new VisualElement();
            bar.AddToClassList("sps-tabs");

            string[] labels =
            {
                T("基础设置", "基本設定", "Setup", "기본 설정"),
                T("牵引设置", "牽引設定", "Traction", "견인 설정"),
                T("菜单与控制", "メニュー制御", "Menu & Controls", "메뉴 · 제어"),
                T("变形模式", "変形モード", "Backend", "변형 모드")
            };
            for (var i = 0; i < labels.Length; i++)
            {
                var idx = i;
                var btn = new Button(() => SwitchTab(idx)) { text = labels[i] };
                btn.AddToClassList("sps-tab-btn");
                _tabButtons[i] = btn;
                bar.Add(btn);
            }

            parent.Add(bar);
        }

        private void SwitchTab(int index)
        {
            _activeTab = Mathf.Clamp(index, 0, 3);
            SessionState.SetInt(TabPrefKey, _activeTab);

            for (var i = 0; i < 4; i++)
            {
                _tabButtons[i]?.EnableInClassList("sps-tab-btn--active", i == _activeTab);
                _tabPages[i]?.EnableInClassList("sps-hidden", i != _activeTab);
            }

            if (_activeTab == 1) UpdateDiagrams();
        }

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

        // ==================================================================
        // Tab 1: 牵引设置（全模块可折叠：示意图 / 范围与形状 / 联动形态键 / 粘连与回弹 / 进阶）
        // ==================================================================

        private VisualElement BuildFeelCurveTab()
        {
            var page = new VisualElement();

            // ---- 折叠模块 1：可视化示意图 ----
            page.Add(CreateCollapsibleCard(
                T("阶段与曲线示意图", "段階・カーブ図解", "Lifecycle & Curves", "단계 및 곡선 도식"),
                FoldDiagramsPrefKey, true, out var diagBody));

            var lifeBox = new VisualElement();
            lifeBox.AddToClassList("sps-diagram-box");
            var lifeTitle = new Label(T(
                "拔出阶段（深入 ← 入口 0mm → 拔出）",
                "引き抜き段階（奥 ← 入口 0mm → 引き抜き）",
                "Pull Axis (Deep ← Entry 0mm → Out)",
                "단계 축 (깊숙이 ← 입구 0mm → 바깥)"));
            lifeTitle.AddToClassList("sps-diagram-title");
            _lifecycleDiagram = new PullLifecycleDiagram();

            var legend1 = new VisualElement();
            legend1.AddToClassList("sps-legend-row");
            legend1.Add(SpsTugUIBind.CreateLegendDot(new Color(0.26f, 0.82f, 1f), T("激活", "有効化", "Arm", "활성화")));
            legend1.Add(SpsTugUIBind.CreateLegendDot(new Color(1f, 0.78f, 0.24f), T("起牵", "開始", "Start", "시작")));
            legend1.Add(SpsTugUIBind.CreateLegendDot(new Color(1f, 0.94f, 0.45f), T("预览", "現在値", "Preview", "미리보기")));

            lifeBox.Add(lifeTitle);
            lifeBox.Add(_lifecycleDiagram);
            lifeBox.Add(legend1);
            diagBody.Add(lifeBox);

            var curveBox = new VisualElement();
            curveBox.AddToClassList("sps-diagram-box");
            curveBox.style.marginBottom = 0;
            var curveHeader = new VisualElement();
            curveHeader.AddToClassList("sps-row-spread");
            var ctLeft = new Label(T("牵引轮廓", "牽引プロファイル", "Stretch Profile", "견인 형태"));
            ctLeft.AddToClassList("sps-diagram-title");
            var ctRight = new Label(T("回弹波形", "弾き戻し波形", "Snap Bounce", "반동 파형"));
            ctRight.AddToClassList("sps-diagram-title");
            curveHeader.Add(ctLeft);
            curveHeader.Add(ctRight);
            _curvesDiagram = new CurveAndBounceDiagram();
            curveBox.Add(curveHeader);
            curveBox.Add(_curvesDiagram);
            diagBody.Add(curveBox);

            // ---- 折叠模块 2：牵引范围与形状 ----
            page.Add(CreateCollapsibleCard(
                T("牵引范围与形状", "牽引範囲と形状", "Range & Shape", "견인 범위 및 형태"),
                FoldGeoPrefKey, true, out var geoCard));

            geoCard.Add(CreateBoundFloatSlider(
                T("最大牵引距离", "最大牽引距離", "Max Stretch Length", "최대 견인 길이"),
                T("皮肤向外拉伸的最大长度（到达「脱钩极限位置」时恰好达到此值）", "皮膚が外へ伸びる最大長（「脱離限界位置」到達時にちょうど100%になります）", "Maximum outward stretch length (reaches 100% at the Snap Release Limit below)", "피부가 바깥으로 늘어나는 최대 길이 ('탈착 한계 위치' 도달 시 100%)"),
                "geometry.maxPullDistance", 0.005f, 0.15f, v => $"{v * 1000f:F1} mm", out _slMaxPull, out _lbMaxPull));
            geoCard.Add(CreateBoundFloatSlider(
                T("脱钩极限位置", "脱離限界位置", "Snap Release Limit", "탈착 한계 위치"),
                T("拔出超过此位置时变形达到满值并立即脱钩回弹（对应 Scene 视图的红色圆环）", "この位置を超えると100%変形から即座に弾き戻ります（Sceneの赤リング）", "Depth where stretch peaks at 100% and immediately snaps back (red ring in Scene View)", "이 위치를 넘으면 최대 변형 후 즉시 튕겨 복귀합니다 (Scene 빨간 링)"),
                "geometry.snapReleaseDepth", -0.02f, 0.15f, SpsTugL10n.FormatSignedMm, out _slSnapRelease, out _lbSnapRelease));
            geoCard.Add(CreateBoundFloatSlider(
                T("开始牵引位置", "牽引開始位置", "Stretch Start Depth", "견인 시작 위치"),
                T("拔出经过此深度时开始带出皮肤，负值表示在入口内提前带出", "この深さを過ぎると皮膚を引き連れ始めます（負値＝入口内部から開始）", "Depth where stretching begins (negative starts inside the socket)", "이 깊이를 지나면 피부를 따라 끌어내기 시작합니다 (음수는 입구 내부)"),
                "geometry.pullStartDepth", -0.08f, 0.02f, SpsTugL10n.FormatSignedMm, out _slPullStart, out _lbPullStart));
            geoCard.Add(CreateBoundFloatSlider(
                T("激活插入深度", "有効化挿入深度", "Arm Insert Depth", "활성화 삽입 깊이"),
                T("必须先深入超过此深度，拔出时才会触发牵引（防止表面轻蹭误触发）", "この深さまで挿入された場合のみ引き抜き時に作動します（誤発動防止）", "Plug must insert deeper than this to arm deformation (prevents surface misfires)", "이 깊이 이상 삽입되어야 빼낼 때 작동합니다 (표면 스침 오작동 방지)"),
                "geometry.latchEnterDepth", -0.15f, -0.005f, v => $"{v * 1000f:F1} mm", out _slLatchEnter, out _lbLatchEnter));
            geoCard.Add(CreateBoundFloatSlider(
                T("牵引集中度", "牽引集中度", "Falloff Power", "견인 집중도"),
                T("越大越集中于入口内圈，越小越平缓带动大片皮肤", "大きいほど入口付近が尖り、小さいほど広範囲を滑らかに引きます", "Higher focuses stretch near the rim; lower stretches a wider area smoothly", "클수록 입구 안쪽에 집중되고, 작을수록 넓은 피부를 부드럽게 변형합니다"),
                "geometry.falloffPower", 0.4f, 4.0f, v => $"{v:F2}", out _slFalloff, out _lbFalloff));

            // ---- 折叠模块 3：联动形态键 ----
            page.Add(CreateCollapsibleCard(
                T("联动形态键", "連動シェイプキー", "Linked BlendShapes", "연동 블렌드셰이프"),
                FoldExtraPrefKey, true, out var extraCard));

            var addBtn = new Button(AddExtraBlendShapeEntry)
            {
                text = T("+ 添加形态键", "+ シェイプキー追加", "+ Add BlendShape", "+ 블렌드셰이프 추가")
            };
            addBtn.AddToClassList("sps-btn");
            addBtn.style.marginLeft = 0;
            addBtn.style.marginBottom = 6;
            extraCard.Add(addBtn);

            _extraListContainer = new VisualElement();
            extraCard.Add(_extraListContainer);

            // ---- 折叠模块 4：粘连、速度与回弹 ----
            page.Add(CreateCollapsibleCard(
                T("粘连、速度与回弹", "粘着・速度・弾き戻し", "Adhesion, Velocity & Snap", "점착 · 속도 및 반동"),
                FoldDynPrefKey, true, out var dynCard));

            _tgInternalDrag = CreateBoundToggle(
                T("深处粘连牵引", "内部粘着牽引", "Deep Adhesion Hold", "내부 점착 견인"),
                T("插入深处（如 80%）只要开始往外拔即触发牵引并保持，中途停顿不回落；推回内部、越过脱钩极限或关闭总开关时释放", "奥に挿入中でも外へ引き始めた瞬間に牽引を維持し、止まっても戻りません。押し戻し・限界突破・スイッチOFFで解除されます", "When inserted deep, pulling outward immediately engages and holds stretch even through pauses; releases on push-in, snap limit, or toggle OFF", "깊숙이 삽입된 상태에서도 바깥으로 빼기 시작하면 즉시 견인을 유지합니다. 다시 밀어 넣거나 한계 도달·스위치 OFF 시 해제됩니다"),
                "dynamics.enableInternalDrag");
            dynCard.Add(_tgInternalDrag);

            _internalDragGroup = new VisualElement();
            _internalDragGroup.style.marginTop = 4;
            _internalDragGroup.Add(CreateBoundFloatSlider(
                T("粘连保持幅度", "粘着保持強度", "Adhesion Hold Strength", "점착 유지 강도"),
                T("深处往外拔触发粘连时保持的最小牵引比例（接近极限时平滑升至 100%）", "奥で引き始めた際に維持する最小牽引率（限界に近づくと滑らかに100%へ到達）", "Minimum stretch held during deep outward pull (ramps smoothly to 100% near snap limit)", "깊은 곳에서 당길 때 유지되는 최소 견인 비율 (한계 부근에서 100%까지 증가)"),
                "dynamics.internalDragStrength", 0.1f, 1f, v => $"{v * 100f:F0}%", out _slInternalDragStrength, out _lbInternalDragStrength));
            _internalDragGroup.Add(CreateBoundFloatSlider(
                T("外拔触发速度", "外引き発動速度", "Pull-Out Trigger Speed", "외부 당김 감지 속도"),
                T("向外拔出速度超过该值即触发粘连（越小越灵敏）", "この速度以上で外へ引くと粘着発動（小さいほど敏感）", "Outward speed needed to engage adhesion (lower = more sensitive)", "이 속도 이상으로 바깥으로 빼면 점착 작동 (작을수록 민감)"),
                "dynamics.internalDragTriggerVelocity", 0.005f, 0.20f, v => $"{v:F3} m/s", out _slInternalDragVel, out _lbInternalDragVel));
            _internalDragGroup.Add(CreateBoundFloatSlider(
                T("触发过渡时长", "粘着発動フェード", "Adhesion Engage Blend", "점착 시작 전환"),
                T("开始外拔进入粘连牵引时的平滑过渡时间", "粘着牽引へ移行する際のフェード時間", "Smooth blend duration when engaging deep adhesion", "내부 점착이 시작될 때의 부드러운 전환 시간"),
                "dynamics.internalDragBlendDuration", 0.02f, 0.40f, SpsTugL10n.FormatSeconds, out _slInternalDragBlend, out _lbInternalDragBlend));
            _internalDragGroup.Add(CreateBoundFloatSlider(
                T("内推回落缓动", "押し戻し緩和時間", "Push-In Ease-Out", "내부 밀기 완화 시간"),
                T("粘连状态下向内推回时的缓动回缩时间（越大越柔和跟手；支持被脱钩回弹 0 延迟抢占，绝不拖慢极限归位）", "粘着状態から押し戻す際の緩和フェード時間（大きいほど滑らか。限界弾き戻しは0遅延で割り込み可能）", "Cushioned ease-out duration when pushing back inward from adhesion (preempted instantly by snap-back)", "점착 상태에서 안으로 밀어 넣을 때 부드럽게 풀리는 시간 (한계 반동 시 즉시 인터럽트됨)"),
                "dynamics.internalDragReleaseDuration", 0.05f, 0.80f, SpsTugL10n.FormatSeconds, out _slInternalDragRelease, out _lbInternalDragRelease));
            dynCard.Add(_internalDragGroup);

            var divDrag = new VisualElement();
            divDrag.AddToClassList("sps-divider");
            dynCard.Add(divDrag);

            _tgVelocityFriction = CreateBoundToggle(
                T("推入微陷与快拔增益", "押し込み凹み・高速加算", "Push-In Dip & Fast-Pull Boost", "삽입 오목 및 빠른 당김 가속"),
                T("推入时皮肤轻微内陷，快速拔出时叠加额外伸长", "押し込み時に少し凹み、速く抜くと追加で伸びます", "Subtle inward dip on push-in and extra stretch on fast pull", "밀어 넣을 때 살짝 들어가고 빠르게 뺄 때 추가로 늘어납니다"),
                "dynamics.enableVelocityFriction");
            dynCard.Add(_tgVelocityFriction);

            _velocityGroup = new VisualElement();
            _velocityGroup.style.marginTop = 4;
            _velocityGroup.Add(CreateBoundFloatSlider(
                T("推入内陷幅度", "押し込み凹み強度", "Push-In Dip Strength", "삽입 오목 강도"),
                T("向内推进时皮肤随之轻微凹陷的程度", "押し込み時の凹み具合", "How much skin dips inward during push-in", "안으로 밀 때 피부가 따라 들어가는 정도"),
                "dynamics.pushInStrength", 0f, 1f, v => $"{v * 100f:F0}%", out _slPushIn, out _lbPushIn));
            _velocityGroup.Add(CreateBoundFloatSlider(
                T("快拔额外伸长", "高速引き加算距離", "Fast-Pull Extra Length", "빠른 당김 추가 길이"),
                T("快速拔出时叠加的额外伸长距离", "素早く抜いた時に上乗せされる伸び量", "Extra stretch added when pulling out rapidly", "빠르게 당길 때 더해지는 추가 길이"),
                "dynamics.velocityPullBoost", 0f, 0.06f, v => $"{v * 1000f:F1} mm", out _slVelBoost, out _lbVelBoost));
            _velocityGroup.Add(CreateBoundFloatSlider(
                T("速度响应平滑", "速度スムージング", "Velocity Smoothing", "속도 반응 부드러움"),
                T("数值越大过渡越平滑，越小响应越跟手", "大きいほど滑らか、小さいほど即応します", "Higher is smoother; lower reacts faster", "클수록 부드럽고 작을수록 즉각 반응합니다"),
                "dynamics.velocitySmoothing", 0.02f, 0.5f, SpsTugL10n.FormatSeconds, out _slVelSmooth, out _lbVelSmooth));
            dynCard.Add(_velocityGroup);

            var div = new VisualElement();
            div.AddToClassList("sps-divider");
            dynCard.Add(div);

            dynCard.Add(CreateBoundFloatSlider(
                T("脱钩回弹耗时", "弾き戻し時間", "Snap-Back Duration", "탄성 복귀 시간"),
                T("越过脱钩极限位置脱离后，皮肤弹回原位的时间", "限界を超えて外れた後、元に戻るまでの時間", "Time for skin to snap back after crossing Snap Release Limit", "탈착 한계를 넘어 분리된 뒤 원래 위치로 돌아오는 시간"),
                "dynamics.snapBackDuration", 0.03f, 0.40f, SpsTugL10n.FormatSeconds, out _slSnapDur, out _lbSnapDur));
            dynCard.Add(CreateBoundFloatSlider(
                T("回弹过冲幅度", "弾きオーバーシュート", "Bounce Overshoot", "반동 과충격 크기"),
                T("弹回原位时的向内过冲抖动幅度（0% = 平滑归位）", "戻った際の内側への揺れ戻り（0% = 揺れなし）", "Inward jelly overshoot when snapping back (0% = clean stop)", "복귀 시 안쪽으로 튕기는 반동 크기 (0% = 깔끔하게 정지)"),
                "dynamics.snapOvershootBounce", 0f, 0.8f, v => $"{v * 100f:F0}%", out _slSnapBounce, out _lbSnapBounce));

            // ---- 折叠模块 5：进阶设置 ----
            page.Add(CreateCollapsibleCard(
                T("进阶：粗细与轴向", "詳細：太さ補正と軸設定", "Advanced: Radius & Axis", "고급: 굵기 및 축 설정"),
                FoldAdvPrefKey, false, out var fold));

            _tgScaleByRadius = CreateBoundToggle(
                T("按物体粗细缩放牵引", "Plug 太さ連動スケール", "Scale Stretch by Plug Radius", "Plug 굵기 비례 스케일"),
                T("避免较细物体触发过大的牵引形变", "細いオブジェクトで過剰に伸びるのを防ぎます", "Prevents very thin plugs from over-stretching", "매우 가는 물체에 과도하게 늘어나는 것을 방지합니다"),
                "geometry.scaleByPlugRadius");
            fold.Add(_tgScaleByRadius);
            _refRadiusRow = CreateBoundFloatSlider(
                T("标准参考半径", "基準 Plug 半径", "Reference Plug Radius", "기준 Plug 반경"),
                T("达到 100% 设定牵引幅度所对应的物体半径", "100% の牽引幅となる標準 Plug 半径", "Plug radius corresponding to 100% configured stretch", "100% 견인 강도에 해당하는 기준 Plug 반경"),
                "geometry.referencePlugRadius", 0.005f, 0.08f, v => $"{v * 1000f:F1} mm", out _slRefRadius, out _lbRefRadius);
            fold.Add(_refRadiusRow);

            var div2 = new VisualElement();
            div2.AddToClassList("sps-divider");
            fold.Add(div2);

            _tgAutoPolarity = CreateBoundToggle(
                T("自动识别向外轴向", "外向き軸を自動判定", "Auto-Detect Outward Axis", "바깥 축 자동 감지"),
                T("自动避免插槽旋转 180° 导致的反向内凹", "ソケットの180°反転による逆変形を自動補正します", "Prevents inverted stretching when socket faces inward", "소켓 반전으로 인한 역방향 변형을 자동으로 방지합니다"),
                "geometry.autoDetectAxisPolarity");
            _tgInvertAxis = CreateBoundToggle(
                T("反转牵引方向", "牽引方向を反転", "Invert Stretch Axis", "견인 방향 반전"),
                T("若预览或实际牵引方向相反，勾选此项翻转", "プレビューや実際の方向が逆の場合にチェックしてください", "Flip the outward axis if stretched inward", "미리보기나 실제 방향이 반대라면 체크하세요"),
                "geometry.invertOutwardAxis");
            _tgOverrideAxis = CreateBoundToggle(
                T("手动偏移原点与轴向", "原点と軸を手動設定", "Manual Origin & Axis", "원점 및 축 수동 설정"),
                T("自定义局部空间偏移与向外方向向量", "ローカル空間の原点オフセットと軸を手動指定します", "Manually specify local-space origin offset and outward vector", "로컬 공간의 원점 오프셋과 바깥 축을 직접 지정합니다"),
                "geometry.overrideSocketAxis");
            fold.Add(_tgAutoPolarity);
            fold.Add(_tgInvertAxis);
            fold.Add(_tgOverrideAxis);

            _overrideAxisGroup = new VisualElement();
            _vfOriginOffset = new Vector3Field(T("原点偏移", "原点オフセット", "Origin Offset", "원점 오프셋"));
            _vfOriginOffset.RegisterValueChangedCallback(evt =>
            {
                if (!_suppressCallbacks) ApplyVector3ToAll("geometry.localOriginOffset", evt.newValue);
            });
            _vfOutwardAxis = new Vector3Field(T("向外轴向", "外向き軸", "Outward Axis", "바깥 축"));
            _vfOutwardAxis.RegisterValueChangedCallback(evt =>
            {
                if (!_suppressCallbacks) ApplyVector3ToAll("geometry.localOutwardAxis", evt.newValue);
            });
            _overrideAxisGroup.Add(_vfOriginOffset);
            _overrideAxisGroup.Add(_vfOutwardAxis);
            fold.Add(_overrideAxisGroup);

            return page;
        }

        // ==================================================================
        // Tab 2: 菜单与控制（总开关 + 手动牵引摆拍轮盘 + 吸附口径轮盘）
        // ==================================================================

        private VisualElement BuildWrapBlendShapesTab()
        {
            var page = new VisualElement();

            // ---- 卡片 1：游戏内菜单与总开关 ----
            var sysCard = CreateCard(T("游戏内菜单与总开关", "ゲーム内メニュー・スイッチ", "In-Game Menu & Switch", "인게임 메뉴 및 스위치"));

            _tgSystemToggle = CreateBoundToggle(
                T("牵引总开关", "牽引メインスイッチ", "Master Toggle", "전체 스위치"),
                T("在 VRChat 表达式菜单添加总开关（1 bit）；关闭后所有牵引形变与形态键立即归零", "VRChat EXメニューにトグルを追加（1 bit）。OFF で全変形・シェイプキーを即座にリセット", "Adds a 1-bit toggle to VRChat Expressions Menu; OFF immediately zeros all deformation", "VRChat EX 메뉴에 토글 추가 (1 bit). 끄면 모든 변형과 블렌드셰이프가 즉시 초기화됩니다"),
                "blendShapes.enableSystemToggle");
            sysCard.Add(_tgSystemToggle);

            _systemToggleBody = new VisualElement();
            _systemToggleBody.style.marginTop = 4;
            _tgSystemDefaultOn = CreateBoundToggle(
                T("进图默认开启", "ワールド入室時デフォルト ON", "Default ON", "입장 시 기본 켜짐"),
                T("进入世界时默认启用牵引系统", "入室時から有効にします", "Active immediately upon loading into a world", "월드 입장 시 자동으로 활성화합니다"),
                "blendShapes.systemToggleDefaultOn");
            _systemToggleBody.Add(_tgSystemDefaultOn);
            sysCard.Add(_systemToggleBody);

            var divMenu = new VisualElement();
            divMenu.AddToClassList("sps-divider");
            sysCard.Add(divMenu);

            _tfMenuFolder = new TextField(T("子菜单名称", "サブメニュー名", "Submenu Name", "서브메뉴 이름"));
            _tfMenuFolder.tooltip = T("多项控件同时启用时收纳进该子菜单；留空则平铺进目标菜单", "複数コントロール有効時にまとめるサブメニュー名（空欄で直接配置）", "Submenu folder name when multiple controls are enabled; blank places flat", "여러 컨트롤 사용 시 묶어둘 서브메뉴 이름 (비워두면 바로 배치)");
            _tfMenuFolder.style.marginBottom = 6;
            _tfMenuFolder.RegisterValueChangedCallback(evt =>
            {
                if (!_suppressCallbacks) ApplyStringToAll("blendShapes.menuFolderName", evt.newValue);
            });
            sysCard.Add(_tfMenuFolder);

            _ofMenuInstallTarget = new ObjectField(T("MA 目标菜单", "MA インストール先", "MA Target Menu", "MA 대상 메뉴"))
            {
                objectType = typeof(VRCExpressionsMenu),
                allowSceneObjects = false,
                tooltip = T("可选：拖入目标 VRCExpressionsMenu；留空则自动并入父级 MA 菜单或 Avatar 根菜单", "任意：挿入先の VRCExpressionsMenu（空欄なら親 MA メニューまたはルートへ自動配置）", "Optional target VRCExpressionsMenu; blank auto-merges with parent MA Menu or root", "선택: 대상 VRCExpressionsMenu (비워두면 상위 MA 메뉴 또는 루트에 자동 배치)")
            };
            _ofMenuInstallTarget.RegisterValueChangedCallback(evt =>
            {
                if (!_suppressCallbacks) ApplyObjectRefToAll("blendShapes.menuInstallTarget", evt.newValue);
            });
            sysCard.Add(_ofMenuInstallTarget);

            var paramFold = new Foldout
            {
                text = T("自定义参数名", "パラメータ名設定", "Parameter Names", "파라미터 이름 설정"),
                value = false
            };
            paramFold.AddToClassList("sps-foldout");
            paramFold.style.marginTop = 6;

            _tfToggleParam = new TextField(T("总开关 (1 bit)", "スイッチ (1 bit)", "Toggle (1 bit)", "스위치 (1 bit)"));
            _tfToggleParam.style.marginBottom = 4;
            _tfToggleParam.RegisterValueChangedCallback(evt =>
            {
                if (!_suppressCallbacks) ApplyStringToAll("blendShapes.systemToggleParameter", evt.newValue);
            });
            _tfWrapParam = new TextField(T("半径轮盘 (8 bits)", "半径ラジアル (8 bits)", "Radius Radial (8 bits)", "반경 래디얼 (8 bits)"));
            _tfWrapParam.style.marginBottom = 4;
            _tfWrapParam.RegisterValueChangedCallback(evt =>
            {
                if (!_suppressCallbacks) ApplyStringToAll("blendShapes.wrapWheelParameter", evt.newValue);
            });
            _tfManualParam = new TextField(T("手动牵引 (8 bits)", "手動牽引 (8 bits)", "Manual Pose (8 bits)", "수동 견인 (8 bits)"));
            _tfManualParam.style.marginBottom = 4;
            _tfManualParam.RegisterValueChangedCallback(evt =>
            {
                if (!_suppressCallbacks) ApplyStringToAll("blendShapes.manualPullWheelParameter", evt.newValue);
            });
            _tfManualResetParam = new TextField(T("牵引复位 (本地 0 bit)", "リセット (ローカル 0 bit)", "Reset Button (Local 0 bit)", "리셋 버튼 (로컬 0 bit)"));
            _tfManualResetParam.RegisterValueChangedCallback(evt =>
            {
                if (!_suppressCallbacks) ApplyStringToAll("blendShapes.manualPullResetParameter", evt.newValue);
            });
            paramFold.Add(_tfToggleParam);
            paramFold.Add(_tfWrapParam);
            paramFold.Add(_tfManualParam);
            paramFold.Add(_tfManualResetParam);
            sysCard.Add(paramFold);

            page.Add(sysCard);

            // ---- 卡片 2：手动牵引轮盘（摆拍） ----
            var manualCard = CreateCard(T("手动牵引轮盘（摆拍）", "手動牽引ラジアル（撮影用）", "Manual Pose Radial", "수동 견인 래디얼 (포즈용)"));

            _tgManualWheel = CreateBoundToggle(
                T("启用手动牵引轮盘与复位按钮", "手動牽引ラジアル + リセットボタン", "Enable Manual Pose Radial & Reset", "수동 견인 래디얼 및 리셋 버튼 활성화"),
                T("生成「手动牵引」(0~100%) 轮盘与「牵引复位」(本地 0 bit) 按钮。轮盘 > 0% 时定格牵引姿势并屏蔽 SPS 触发；归零或按下复位后立即恢复 SPS 触发", "「手動牽引」(0〜100%) と「リセット」(ローカル 0 bit) を生成。> 0% で姿勢固定＆SPS無効、0 に戻すと即復帰します", "Adds Manual Pose radial (0–100%) and 0-bit Reset button. Locks out SPS while > 0% and resumes SPS immediately at 0%", "수동 견인(0~100%) 래디얼과 0-bit 리셋 버튼을 추가합니다. 0% 초과 시 SPS를 차단하고 0% 복귀 시 즉시 재개합니다"),
                "blendShapes.enableManualPullWheel");
            manualCard.Add(_tgManualWheel);
            _manualWheelBody = new VisualElement();
            manualCard.Add(_manualWheelBody);

            page.Add(manualCard);

            // ---- 卡片 3：半径调节轮盘（吸附生效） ----
            var wheelCard = CreateCard(T("半径调节轮盘（吸附生效）", "半径調整ラジアル（吸着時有効）", "Radius Radial (Attach-Only)", "반경 조절 래디얼 (흡착 시 활성)"));

            _tgWrapWheel = CreateBoundToggle(
                T("启用半径调节轮盘", "半径調整ラジアルを有効化", "Enable Radius Radial", "반경 조절 래디얼 활성화"),
                T("仅在 SPS 吸附触发（或开启手动摆拍）时生效，由 0~100% 轮盘独立驱动下方选中的单个形态键，脱离吸附自动归零", "SPS 吸着時（または手動ポーズ中）のみ有効になり、選択した単一シェイプキーを 0〜100% で制御します（非吸着時は自動 0）", "Active only while SPS is attached (or in Manual Pose); drives the selected BlendShape 0–100% and auto-zeros on detach", "SPS 흡착 시(또는 수동 포즈 시)에만 작동하며 선택한 블렌드셰이프 하나를 0~100%로 제어합니다 (분리 시 자동 0)"),
                "blendShapes.enableWrapWheel");
            wheelCard.Add(_tgWrapWheel);

            _wrapWheelBody = new VisualElement();
            _wrapWheelBody.style.marginTop = 6;

            _wrapWheelBody.Add(CreateSlotHeader(
                T("绑定形态键", "対象シェイプキー", "Target BlendShape", "대상 블렌드셰이프"),
                string.Empty));

            var pickRow = new VisualElement();
            pickRow.AddToClassList("sps-row");
            pickRow.style.marginBottom = 8;
            _preTugPickerBtn = new Button(OpenPreTugBlendShapePicker)
            {
                text = T("点击选择形态键...", "シェイプキーを選択...", "Select BlendShape...", "블렌드셰이프 선택...")
            };
            _preTugPickerBtn.AddToClassList("sps-picker-btn");

            var clearShapeBtn = new Button(() => ApplyStringToAll("blendShapes.preTugBlendShapeName", string.Empty))
            {
                text = "×",
                tooltip = T("清除", "クリア", "Clear", "해제")
            };
            clearShapeBtn.AddToClassList("sps-btn-danger");

            pickRow.Add(_preTugPickerBtn);
            pickRow.Add(clearShapeBtn);
            _wrapWheelBody.Add(pickRow);

            _wrapWheelBody.Add(CreateBoundFloatSlider(
                T("轮盘默认刻度", "デフォルト目盛り", "Default Value", "기본값"),
                T("进入世界时轮盘的默认刻度（0% ~ 100%）", "入室時の初期目盛り（0%〜100%）", "Initial radial value when loading into a world (0–100%)", "월드 입장 시 기본 래디얼 값 (0~100%)"),
                "blendShapes.wrapWheelDefaultValue", 0f, 1f, v => $"{v * 100f:F0}%", out _slWheelDefault, out _lbWheelDefault));

            _wrapWheelBody.Add(CreateBoundFloatSlider(
                T("满格最大权重", "最大ウェイト (100%時)", "Max Weight (at 100%)", "최대 가중치 (100% 시)"),
                T("轮盘转到 100% 时该形态键达到的最大权重", "ラジアル 100% 時のシェイプキー最大値", "BlendShape weight reached when radial is at 100%", "래디얼 100% 시 도달하는 블렌드셰이프 최대 가중치"),
                "blendShapes.wrapWheelMaxWeight", 0f, 100f, v => $"{v:F0}%", out _slWrapWheelMax, out _lbWrapWheelMax));

            wheelCard.Add(_wrapWheelBody);

            page.Add(wheelCard);

            return page;
        }

        // ==================================================================
        // Tab 3: 变形模式（2×2 模式卡片 + 对应参数 + 遮罩格式）
        // ==================================================================

        private VisualElement BuildBackendTab()
        {
            var page = new VisualElement();

            // ---- 卡片 1：2x2 实现方式 ----
            var modeCard = CreateCard(T("变形实现方式", "変形方式", "Deformation Backend", "변형 방식"));

            var grid = new VisualElement();
            grid.AddToClassList("sps-mode-grid");

            _modeCards[0] = CreateModeCard(
                T("自动选择 (推荐)", "自動選択 (推奨)", "Auto (Recommended)", "자동 선택 (권장)"),
                T("按材质自动匹配方案", "マテリアル自動判定", "Matches shader automatically", "머티리얼 자동 매칭"),
                SpsTugBackendMode.Auto);
            _modeCards[1] = CreateModeCard(
                T("形态键变形", "シェイプキー変形", "BlendShape", "블렌드셰이프 변형"),
                T("不改材质，全着色器兼容", "マテリアル非改変", "Zero material changes", "머티리얼 변경 없음"),
                SpsTugBackendMode.BuildTimeSubdivBlendShape);
            _modeCards[2] = CreateModeCard(
                T("GPU 实时细分", "GPU リアルタイム細分化", "GPU Tessellation", "GPU 실시간 세분화"),
                T("同源支持 lilToon / Poiyomi", "lilToon / Poiyomi 対応", "lilToon / Poiyomi DX11 tess", "lilToon / Poiyomi 지원"),
                SpsTugBackendMode.GpuShaderTessellation);
            _modeCards[3] = CreateModeCard(
                T("动骨物理回弹", "PhysBone 物理揺れ", "Procedural PhysBone", "PhysBone 물리 반동"),
                T("生成 PhysBone 物理晃动", "PhysBone 物理弾性", "Procedural PhysBone", "PhysBone 물리 반동"),
                SpsTugBackendMode.ProceduralBonePhysBone);

            for (var i = 0; i < 4; i++) grid.Add(_modeCards[i]);
            modeCard.Add(grid);

            _tgAutoAggressive = new Toggle(T(
                "优先使用 GPU 细分（lilToon / Poiyomi）",
                "GPU 細分化を優先（lilToon / Poiyomi）",
                "Prefer GPU Tessellation (lilToon / Poiyomi)",
                "GPU 세분화 우선 사용 (lilToon / Poiyomi)"))
            {
                tooltip = T(
                    "识别到 lilToon 或 Poiyomi 材质时自动走同源 GPU 曲面细分，失败时自动回退为形态键变形",
                    "lilToon / Poiyomi を検出時に同源 GPU 細分化を使用し、失敗時は自動でシェイプキーにフォールバック",
                    "Automatically uses same-source GPU tessellation on lilToon/Poiyomi with safe fallback",
                    "lilToon / Poiyomi 감지 시 동원 GPU 세분화를 우선 사용하며 실패 시 안전하게 폴백합니다")
            };
            _tgAutoAggressive.style.marginTop = 2;
            _tgAutoAggressive.RegisterValueChangedCallback(evt =>
            {
                if (_suppressCallbacks) return;
                SetBackendMode(evt.newValue ? SpsTugBackendMode.AutoAggressive : SpsTugBackendMode.Auto);
            });
            modeCard.Add(_tgAutoAggressive);

            _backendInfoBanner = new Label();
            _backendInfoBanner.AddToClassList("sps-hint-badge");
            modeCard.Add(_backendInfoBanner);

            page.Add(modeCard);

            // ---- 动态卡片 A：网格局部预细分（形态键 & 动骨模式均可用） ----
            _pathBCard = CreateCard(T("网格局部预细分（形态键 / 动骨通用）", "ローカル事前細分化（シェイプキー / PhysBone共通）", "Local Pre-Subdivision (BlendShape / PhysBone)", "국소 사전 세분화 (블렌드셰이프 / PhysBone 공용)"));
            var subdivHeader = CreateSlotHeader(
                T("细分阶数", "細分化レベル", "Subdivision Level", "세분화 단계"),
                T("1阶=×4 · 2阶=×16 · 3阶=×64", "Lv1=×4 · Lv2=×16 · Lv3=×64", "Lv1=×4 · Lv2=×16 · Lv3=×64", "1단계=×4 · 2단계=×16 · 3단계=×64"));
            _pathBCard.Add(subdivHeader);

            var subdivSeg = new VisualElement();
            subdivSeg.AddToClassList("sps-seg-group");
            string[] lvLabels =
            {
                T("关闭", "オフ", "Off", "끄기"),
                T("1 阶", "1 段階", "Lv 1", "1 단계"),
                T("2 阶", "2 段階", "Lv 2", "2 단계"),
                T("3 阶", "3 段階", "Lv 3", "3 단계")
            };
            for (var i = 0; i < 4; i++)
            {
                var lv = i;
                var btn = new Button(() => ApplyIntToAll("tessellation.buildTimeSubdivLevels", lv)) { text = lvLabels[i] };
                btn.AddToClassList("sps-seg-btn");
                _subdivLevelBtns[i] = btn;
                subdivSeg.Add(btn);
            }
            _pathBCard.Add(subdivSeg);

            var preSubRow = new VisualElement();
            preSubRow.AddToClassList("sps-row");
            preSubRow.style.marginTop = 8;

            _preSubdivNowBtn = new Button(RunManualPreSubdivide)
            {
                text = T("提前生成细分网格", "事前細分化メッシュ生成", "Pre-Subdivide Mesh Now", "세분화 메시 미리 생성"),
                tooltip = T("立即在编辑期按遮罩生成并保存无裂缝局部细分网格资产（保留全部形态键与原始法线），避免上传构建期耗时", "マスク領域を編集時に事前細分化して保存します（全シェイプキー・法線を保持しビルド時間短縮）", "Bake a watertight pre-subdivided mesh asset right now (preserves all BlendShapes & normals, zero upload overhead)", "편집 시 마스크 영역을 미리 세분화해 에셋으로 저장합니다 (블렌드셰이프/법선 유지, 업로드 지연 0)")
            };
            _preSubdivNowBtn.AddToClassList("sps-btn-primary");
            _preSubdivNowBtn.style.flexGrow = 1;

            _restoreOrigMeshBtn = new Button(RunRestoreOriginalMesh)
            {
                text = T("还原原始网格", "元メッシュに戻す", "Restore Original", "원본 메시 복원"),
                tooltip = T("一键切回细分前的原始 FBX 网格", "細分化前の元メッシュにワンクリックで戻します", "Switch back to the original un-subdivided mesh", "세분화 전 원본 메시로 되돌립니다")
            };
            _restoreOrigMeshBtn.AddToClassList("sps-btn");

            preSubRow.Add(_preSubdivNowBtn);
            preSubRow.Add(_restoreOrigMeshBtn);
            _pathBCard.Add(preSubRow);

            _pathBSubdivNote = new Label();
            _pathBSubdivNote.AddToClassList("sps-hint-badge");
            _pathBCard.Add(_pathBSubdivNote);
            page.Add(_pathBCard);

            // ---- 动态卡片 B：GPU 细分设置 ----
            _pathACard = CreateCard(T("GPU 细分与画质同步", "GPU 細分化と描画同期", "GPU Tessellation & Pass Sync", "GPU 세분화 및 패스 동기화"));
            _pathACard.Add(CreateBoundFloatSlider(
                T("细分密度", "細分化倍率", "Tessellation Factor", "세분화 배율"),
                T("DX11 硬件曲面细分倍率（推荐 8x ~ 16x，静止时恒为 1x）", "DX11 テッセレーション倍率（推奨 8x〜16x、静止時は 1x）", "DX11 hardware tessellation multiplier (8x–16x recommended; 1x at rest)", "DX11 테셀레이션 배율 (8x~16x 권장, 정지 시 항상 1x)"),
                "tessellation.maxTessellationFactor", 1f, 24f, v => $"{v:F1}x", out _slMaxTess, out _lbMaxTess));
            _pathACard.Add(CreateBoundFloatSlider(
                T("边缘圆润度", "エッジ滑らかさ (Phong)", "Phong Smoothing", "가장자리 부드러움 (Phong)"),
                T("拉伸前平滑低模多边形折棱（Phong 平滑）", "ローポリの角を滑らかに補間します（Phong 補間）", "Smooths low-poly silhouette creases before stretching", "당기기 전 로우폴리 각짐을 부드럽게 보정합니다"),
                "tessellation.phongSmoothing", 0f, 1f, v => $"{v * 100f:F0}%", out _slPhong, out _lbPhong));
            _tgSyncOutline = CreateBoundToggle(
                T("描边同步变形", "アウトライン同期変形", "Sync Outline Pass", "외곽선 동기 변형"),
                T("让 lilToon / Poiyomi 描边随牵引同步变形，避免描边错位", "lilToon / Poiyomi のアウトラインも一緒に変形させます", "Deform lilToon/Poiyomi outline pass alongside the mesh", "lilToon / Poiyomi 외곽선도 함께 변형하여 어긋남을 방지합니다"),
                "tessellation.syncOutlinePass");
            _tgSyncShadow = CreateBoundToggle(
                T("阴影同步变形", "影（ShadowCaster）同期変形", "Sync ShadowCaster Pass", "그림자 동기 변형"),
                T("让自阴影随牵引后的新轮廓同步变化", "影の輪郭も変形に追従させます", "Keep self-shadows aligned with the stretched silhouette", "그림자 윤곽도 늘어난 형태에 맞춰 동기화합니다"),
                "tessellation.syncShadowCasterPass");
            _pathACard.Add(_tgSyncOutline);
            _pathACard.Add(_tgSyncShadow);
            page.Add(_pathACard);

            // ---- 动态卡片 C：动骨 PhysBone 参数 ----
            _pathCCard = CreateCard(T("动骨物理参数", "PhysBone 物理パラメータ", "PhysBone Parameters", "PhysBone 물리 설정"));
            _pathCCard.Add(CreateBoundFloatSlider(T("回弹速度 (Pull)", "戻り速度 (Pull)", "Pull", "복원력 (Pull)"), T("牵引脱离后恢复原位的速度", "元の位置へ戻る速さ", "Return speed to rest pose", "원래 위치로 돌아오는 속도"), "physBone.pull", 0.1f, 1f, v => $"{v:F2}", out _slPbPull, out _lbPbPull));
            _pathCCard.Add(CreateBoundFloatSlider(T("果冻弹性 (Spring)", "弾性 (Spring)", "Spring", "탄성 (Spring)"), T("回弹时的颤动幅度", "戻った際のぷるぷる感", "Jiggle elasticity on snap-back", "복귀 시 출렁임 강도"), "physBone.spring", 0.1f, 1f, v => $"{v:F2}", out _slPbSpring, out _lbPbSpring));
            _pathCCard.Add(CreateBoundFloatSlider(T("形状硬度 (Stiffness)", "硬さ (Stiffness)", "Stiffness", "강성 (Stiffness)"), T("保持原始轮廓的刚度", "元の形を保つ硬さ", "Stiffness preserving original silhouette", "원래 형태를 유지하는 단단함"), "physBone.stiffness", 0f, 1f, v => $"{v:F2}", out _slPbStiff, out _lbPbStiff));
            _pathCCard.Add(CreateBoundFloatSlider(T("防走动误晃 (Immobile)", "移動揺れ抑制 (Immobile)", "Immobile", "이동 흔들림 억제 (Immobile)"), T("抑制日常跑跳引发的多余晃动", "歩行やジャンプ時の不要な揺れを抑制", "Reduces unwanted bounce while walking/jumping", "걷거나 뛸 때 생기는 불필요한 흔들림 억제"), "physBone.immobile", 0f, 1f, v => $"{v:F2}", out _slPbImmobile, out _lbPbImmobile));

            var divPb = new VisualElement();
            divPb.AddToClassList("sps-divider");
            _pathCCard.Add(divPb);

            _tgFourWayTilt = CreateBoundToggle(
                T("斜向拔出自动倾斜", "斜め引き自動チルト", "4-Way Directional Tilt", "사선 당김 자동 기울기"),
                T("侧向拔出时皮肤朝拔出方向偏转（会新增 4 个本地 Contact）", "斜め方向に抜くとその側へ傾きます（ローカル Contact×4 追加）", "Tilts toward off-axis pull direction (adds 4 local Contacts)", "비스듬히 뺄 때 해당 방향으로 기울어집니다 (로컬 Contact 4개 추가)"),
                "physBone.enableFourWayContactTilt");
            _pathCCard.Add(_tgFourWayTilt);

            _tiltAngleWrap = new VisualElement();
            _tiltAngleWrap.style.marginTop = 4;
            _tiltAngleWrap.Add(CreateBoundFloatSlider(
                T("最大倾斜角", "最大チルト角", "Max Tilt Angle", "최대 기울기 각도"),
                T("斜向拔出时允许偏转的最大角度", "斜め引き時の最大傾斜角度", "Maximum tilt angle during angled pull", "사선 당김 시 허용되는 최대 기울기 각도"),
                "physBone.maxTiltAngle", 0f, 45f, v => $"{v:F0}°", out _slMaxTilt, out _lbMaxTilt));
            _pathCCard.Add(_tiltAngleWrap);
            page.Add(_pathCCard);

            // ---- 卡片 4：遮罩通道格式 ----
            var maskModeCard = CreateCard(T("遮罩通道格式", "マスクチャンネル形式", "Mask Channel Format", "마스크 채널 형식"));
            var maskSeg = new VisualElement();
            maskSeg.AddToClassList("sps-seg-group");
            _maskSingleBtn = new Button(() => ApplyEnumToAll("maskChannelMode", (int)SpsTugMaskChannelMode.SingleChannelAutoDerive))
            {
                text = T("黑白灰度", "グレースケール", "Grayscale", "흑백 그레이스케일")
            };
            _maskSingleBtn.AddToClassList("sps-seg-btn");
            _maskRgbaBtn = new Button(() => ApplyEnumToAll("maskChannelMode", (int)SpsTugMaskChannelMode.FourChannelRGBA))
            {
                text = T("RGBA 四通道", "RGBA 4ch", "RGBA 4-Channel", "RGBA 4채널")
            };
            _maskRgbaBtn.AddToClassList("sps-seg-btn");
            maskSeg.Add(_maskSingleBtn);
            maskSeg.Add(_maskRgbaBtn);
            maskModeCard.Add(maskSeg);

            _maskModeDesc = new Label();
            _maskModeDesc.AddToClassList("sps-hint-badge");
            maskModeCard.Add(_maskModeDesc);
            page.Add(maskModeCard);

            return page;
        }

        // ==================================================================
        // 全量状态刷新
        // ==================================================================

        private void RefreshAllFromComponent()
        {
            var comp = FirstComponent;
            if (comp == null || _root == null) return;

            _suppressCallbacks = true;
            try
            {
                serializedObject.Update();

                // Hero & 诊断
                RefreshDiagnostics(comp);

                // Tab 0
                _socketField.SetValueWithoutNotify(comp.targetSpsSocket);
                _meshField.SetValueWithoutNotify(comp.targetMesh);
                _maskField.SetValueWithoutNotify(comp.stretchMask);

                RefreshMeshAndSubmesh(comp);
                RefreshMaskThumb(comp);
                _previewStretchVal.text = FormatPreviewStretch(_previewStretch);
                SyncPreviewFlags();
                RefreshPreviewStatusOnly();

                // Tab 1
                var geo = comp.geometry ?? new SpsTugGeometrySettings();
                var dyn = comp.dynamics ?? new SpsTugDynamicsSettings();
                SetSlider(_slMaxPull, _lbMaxPull, geo.maxPullDistance, v => $"{v * 1000f:F1} mm");
                SetSlider(_slSnapRelease, _lbSnapRelease, geo.snapReleaseDepth, SpsTugL10n.FormatSignedMm);
                SetSlider(_slPullStart, _lbPullStart, geo.pullStartDepth, SpsTugL10n.FormatSignedMm);
                SetSlider(_slLatchEnter, _lbLatchEnter, geo.latchEnterDepth, v => $"{v * 1000f:F1} mm");
                SetSlider(_slFalloff, _lbFalloff, geo.falloffPower, v => $"{v:F2}");

                _tgInternalDrag.SetValueWithoutNotify(dyn.enableInternalDrag);
                _internalDragGroup.EnableInClassList("sps-hidden", !dyn.enableInternalDrag);
                SetSlider(_slInternalDragStrength, _lbInternalDragStrength, dyn.internalDragStrength, v => $"{v * 100f:F0}%");
                SetSlider(_slInternalDragVel, _lbInternalDragVel, dyn.internalDragTriggerVelocity, v => $"{v:F3} m/s");
                SetSlider(_slInternalDragBlend, _lbInternalDragBlend, dyn.internalDragBlendDuration, SpsTugL10n.FormatSeconds);
                SetSlider(_slInternalDragRelease, _lbInternalDragRelease, dyn.internalDragReleaseDuration, SpsTugL10n.FormatSeconds);

                _tgVelocityFriction.SetValueWithoutNotify(dyn.enableVelocityFriction);
                _velocityGroup.EnableInClassList("sps-hidden", !dyn.enableVelocityFriction);
                SetSlider(_slPushIn, _lbPushIn, dyn.pushInStrength, v => $"{v * 100f:F0}%");
                SetSlider(_slVelBoost, _lbVelBoost, dyn.velocityPullBoost, v => $"{v * 1000f:F1} mm");
                SetSlider(_slVelSmooth, _lbVelSmooth, dyn.velocitySmoothing, SpsTugL10n.FormatSeconds);
                SetSlider(_slSnapDur, _lbSnapDur, dyn.snapBackDuration, SpsTugL10n.FormatSeconds);
                SetSlider(_slSnapBounce, _lbSnapBounce, dyn.snapOvershootBounce, v => $"{v * 100f:F0}%");

                _tgScaleByRadius.SetValueWithoutNotify(geo.scaleByPlugRadius);
                _refRadiusRow.EnableInClassList("sps-hidden", !geo.scaleByPlugRadius);
                SetSlider(_slRefRadius, _lbRefRadius, geo.referencePlugRadius, v => $"{v * 1000f:F1} mm");
                _tgAutoPolarity.SetValueWithoutNotify(geo.autoDetectAxisPolarity);
                _tgInvertAxis.SetValueWithoutNotify(geo.invertOutwardAxis);
                _tgOverrideAxis.SetValueWithoutNotify(geo.overrideSocketAxis);
                _overrideAxisGroup.EnableInClassList("sps-hidden", !geo.overrideSocketAxis);
                _vfOriginOffset.SetValueWithoutNotify(geo.localOriginOffset);
                _vfOutwardAxis.SetValueWithoutNotify(geo.localOutwardAxis);

                UpdateDiagrams();

                // Tab 2: 菜单与适配
                var bs = comp.blendShapes ?? new SpsTugBlendShapeSettings();
                _tgSystemToggle.SetValueWithoutNotify(bs.enableSystemToggle);
                _systemToggleBody.EnableInClassList("sps-hidden", !bs.enableSystemToggle);
                _tgSystemDefaultOn.SetValueWithoutNotify(bs.systemToggleDefaultOn);
                _tfMenuFolder.SetValueWithoutNotify(bs.menuFolderName ?? string.Empty);
                _ofMenuInstallTarget.SetValueWithoutNotify(bs.menuInstallTarget);
                _tfToggleParam.SetValueWithoutNotify(bs.systemToggleParameter ?? string.Empty);
                _tfWrapParam.SetValueWithoutNotify(bs.wrapWheelParameter ?? string.Empty);
                _tfManualParam.SetValueWithoutNotify(bs.manualPullWheelParameter ?? string.Empty);
                _tfManualResetParam.SetValueWithoutNotify(bs.manualPullResetParameter ?? string.Empty);

                _tgManualWheel.SetValueWithoutNotify(bs.enableManualPullWheel);
                _manualWheelBody.EnableInClassList("sps-hidden", !bs.enableManualPullWheel);

                _tgWrapWheel.SetValueWithoutNotify(bs.enableWrapWheel);
                _wrapWheelBody.EnableInClassList("sps-hidden", !bs.enableWrapWheel);
                UpdateBlendShapePickerButton(_preTugPickerBtn, comp.targetMesh, bs.preTugBlendShapeName);
                SetSlider(_slWheelDefault, _lbWheelDefault, bs.wrapWheelDefaultValue, v => $"{v * 100f:F0}%");
                SetSlider(_slWrapWheelMax, _lbWrapWheelMax, bs.wrapWheelMaxWeight, v => $"{v:F0}%");

                SyncOrRebuildExtraBlendShapeList(comp);

                // Tab 3
                RefreshBackendSection(comp);
            }
            finally
            {
                _suppressCallbacks = false;
            }
        }

        private void RefreshDiagnostics(SpsSocketTugComponent comp)
        {
            SpsTugDiagnostics diag;
            try
            {
                diag = SpsTugValidator.Validate(comp);
            }
            catch (Exception e)
            {
                diag = new SpsTugDiagnostics();
                diag.Error(T("校验失败：", "検証エラー：", "Validation failed: ", "검증 실패: ") + e.Message);
            }

            var hasImportIssue = comp.stretchMask != null && TryInspectMaskImport(comp.stretchMask, out var sRgb, out var compTex, out var mip) && (sRgb || compTex || mip);
            var meshUnreadable = comp.targetMesh != null && comp.targetMesh.sharedMesh != null && !comp.targetMesh.sharedMesh.isReadable;

            _statusPill.RemoveFromClassList("sps-status-ready");
            _statusPill.RemoveFromClassList("sps-status-warn");
            _statusPill.RemoveFromClassList("sps-status-error");

            if (diag.HasErrors)
            {
                _statusPill.text = T("● 待修复", "● 要修正", "● Needs Fix", "● 수정 필요");
                _statusPill.AddToClassList("sps-status-error");
            }
            else if (diag.Warnings.Count > 0 || hasImportIssue)
            {
                _statusPill.text = T("● 可构建 · 有建议", "● 準備OK・推奨あり", "● Ready · Tips", "● 준비됨 · 권장사항");
                _statusPill.AddToClassList("sps-status-warn");
            }
            else
            {
                _statusPill.text = T("● 已就绪", "● 準備完了", "● Ready", "● 준비 완료");
                _statusPill.AddToClassList("sps-status-ready");
            }

            _heroSub.text = DescribeActiveEngineSummary(comp);

            // 紧凑告警条 + 一键修复按钮
            _alertActions.Clear();
            var messages = new List<string>();
            if (targets.Length > 1)
            {
                messages.Add(T(
                    $"多选编辑中（共 {targets.Length} 个组件），参数修改将同步应用。",
                    $"複数選択中（{targets.Length} 件）：変更はすべてに同時適用されます。",
                    $"Multi-editing {targets.Length} components.",
                    $"{targets.Length}개 컴포넌트 동시 편집 중입니다."));
            }
            foreach (var err in diag.Errors) messages.Add("✗ " + err);
            foreach (var warn in diag.Warnings) messages.Add("! " + warn);
            if (hasImportIssue && diag.Warnings.Count == 0)
            {
                messages.Add(T(
                    "i 遮罩贴图开启了 sRGB / 压缩 / Mipmap，建议点击下方按钮一键优化导入设置。",
                    "i マスク画像で sRGB / 圧縮 / Mipmap が有効です。下のボタンで最適化を推奨します。",
                    "i Mask texture has sRGB / Compression / Mipmap enabled. Click below to optimize.",
                    "i 마스크 텍스처에 sRGB / 압축 / Mipmap이 켜져 있습니다. 아래 버튼으로 최적화하세요."));
            }

            if (messages.Count == 0)
            {
                _alertBox.AddToClassList("sps-hidden");
                return;
            }

            _alertBox.RemoveFromClassList("sps-hidden");
            _alertBox.RemoveFromClassList("sps-alert-error");
            _alertBox.RemoveFromClassList("sps-alert-warn");
            _alertBox.RemoveFromClassList("sps-alert-info");
            _alertBox.AddToClassList(diag.HasErrors ? "sps-alert-error" : (diag.Warnings.Count > 0 ? "sps-alert-warn" : "sps-alert-info"));
            _alertText.text = string.Join("\n", messages);

            if (comp.targetMesh == null)
                AddAlertAction(T("自动找 Body", "Body 自動検索", "Auto Body", "Body 자동 찾기"), AutoLocateBody);
            if (SpsTugSocketResolver.ResolveSocketComponent(comp) == null)
                AddAlertAction(T("选择 Socket ▾", "Socket 選択 ▾", "Pick Socket ▾", "소켓 선택 ▾"), () => ShowSocketMenu(comp));
            if (meshUnreadable)
                AddAlertAction(T("开启 Read/Write", "Read/Write 有効化", "Enable Read/Write", "Read/Write 켜기"), () => FixMeshReadWrite(comp.targetMesh.sharedMesh), true);
            if (hasImportIssue)
                AddAlertAction(T("优化贴图导入", "インポート最適化", "Optimize Mask Import", "마스크 임포트 최적화"), OptimizeMaskImport);
        }

        private void AddAlertAction(string text, Action onClick, bool primary = false)
        {
            var btn = new Button(onClick) { text = text };
            btn.AddToClassList(primary ? "sps-btn-primary" : "sps-btn");
            btn.style.marginLeft = 0;
            btn.style.marginRight = 5;
            btn.style.marginBottom = 2;
            btn.style.height = 22;
            _alertActions.Add(btn);
        }

        private void RefreshMeshAndSubmesh(SpsSocketTugComponent comp)
        {
            var smr = comp.targetMesh;
            var mesh = smr != null ? smr.sharedMesh : null;
            if (mesh == null)
            {
                _meshMetaLabel.text = T("未指定", "未設定", "Unassigned", "미지정");
                _submeshRow.AddToClassList("sps-hidden");
                return;
            }

            _meshMetaLabel.text = T(
                $"{mesh.name} · {mesh.vertexCount:N0} 顶点 · {mesh.blendShapeCount} 形态键",
                $"{mesh.name} · {mesh.vertexCount:N0} 頂点 · {mesh.blendShapeCount} SK",
                $"{mesh.name} · {mesh.vertexCount:N0} verts · {mesh.blendShapeCount} shapes",
                $"{mesh.name} · {mesh.vertexCount:N0} 정점 · {mesh.blendShapeCount} 셰이프");

            if (mesh.subMeshCount <= 1)
            {
                _submeshRow.AddToClassList("sps-hidden");
                return;
            }

            _submeshRow.RemoveFromClassList("sps-hidden");
            var tess = comp.tessellation ?? new SpsTugTessellationSettings();
            var isAuto = tess.autoDetectSubmeshIndex;
            _submeshAutoBtn.EnableInClassList("sps-seg-btn--active", isAuto);
            _submeshManualBtn.EnableInClassList("sps-seg-btn--active", !isAuto);
            _submeshDropdown.EnableInClassList("sps-hidden", isAuto);

            var mats = smr.sharedMaterials;
            var choices = new List<string>(mesh.subMeshCount);
            for (var i = 0; i < mesh.subMeshCount; i++)
            {
                var matName = mats != null && i < mats.Length && mats[i] != null
                    ? mats[i].name
                    : T("<空材质>", "<なし>", "<None>", "<없음>");
                var tris = mesh.GetIndexCount(i) / 3u;
                choices.Add(T($"[{i}] {matName}（{tris:N0} 面）", $"[{i}] {matName}（{tris:N0} 三角形）", $"[{i}] {matName} ({tris:N0} tris)", $"[{i}] {matName} ({tris:N0} 삼각형)"));
            }

            _submeshDropdown.choices = choices;
            _submeshDropdown.index = Mathf.Clamp(tess.manualSubmeshIndex, 0, choices.Count - 1);
        }

        private void RefreshMaskThumb(SpsSocketTugComponent comp)
        {
            var isRgba = comp.maskChannelMode == SpsTugMaskChannelMode.FourChannelRGBA;
            _maskChanSeg?.EnableInClassList("sps-hidden", !isRgba);
            if (!isRgba) _maskChannelView = MaskChannelPreviewElement.ChannelView.All;

            for (var i = 0; i < 4; i++)
            {
                _maskChanBtns[i]?.EnableInClassList("sps-seg-btn--active", i == (int)_maskChannelView);
            }

            _maskThumb.SetMask(comp.stretchMask, comp.maskChannelMode, _maskChannelView);

            if (comp.stretchMask == null)
            {
                _maskMetaLabel.text = T("未指定", "未設定", "Unassigned", "미지정");
            }
            else
            {
                var modeTxt = isRgba ? "RGBA" : T("黑白灰度", "グレースケール", "Grayscale", "흑백");
                _maskMetaLabel.text = $"{comp.stretchMask.width}×{comp.stretchMask.height} · {modeTxt}";
            }
        }

        private void RefreshBackendSection(SpsSocketTugComponent comp)
        {
            var mode = comp.backendMode;
            var isAutoFamily = mode == SpsTugBackendMode.Auto || mode == SpsTugBackendMode.AutoAggressive;

            _modeCards[0].EnableInClassList("sps-mode-card--active", isAutoFamily);
            _modeCards[1].EnableInClassList("sps-mode-card--active", mode == SpsTugBackendMode.BuildTimeSubdivBlendShape);
            _modeCards[2].EnableInClassList("sps-mode-card--active", mode == SpsTugBackendMode.GpuShaderTessellation);
            _modeCards[3].EnableInClassList("sps-mode-card--active", mode == SpsTugBackendMode.ProceduralBonePhysBone);

            _tgAutoAggressive.EnableInClassList("sps-hidden", !isAutoFamily);
            _tgAutoAggressive.SetValueWithoutNotify(mode == SpsTugBackendMode.AutoAggressive);

            var effective = ResolveEffectiveBackend(comp, out var compatHint);
            _backendInfoBanner.text = compatHint;

            var showCpuSubdiv = effective == SpsTugBackendMode.BuildTimeSubdivBlendShape ||
                                effective == SpsTugBackendMode.ProceduralBonePhysBone;
            _pathBCard.EnableInClassList("sps-hidden", !showCpuSubdiv);
            _pathACard.EnableInClassList("sps-hidden", effective != SpsTugBackendMode.GpuShaderTessellation);
            _pathCCard.EnableInClassList("sps-hidden", effective != SpsTugBackendMode.ProceduralBonePhysBone);

            var tess = comp.tessellation ?? new SpsTugTessellationSettings();
            var lv = Mathf.Clamp(tess.buildTimeSubdivLevels, 0, 3);
            for (var i = 0; i < 4; i++)
            {
                _subdivLevelBtns[i]?.EnableInClassList("sps-seg-btn--active", i == lv);
            }

            var manualTargetLv = lv > 0 ? lv : 1;
            if (_preSubdivNowBtn != null)
            {
                _preSubdivNowBtn.text = T(
                    $"提前生成细分网格 ({manualTargetLv} 阶)",
                    $"事前細分化メッシュ生成 ({manualTargetLv}段階)",
                    $"Pre-Subdivide Mesh (Lv {manualTargetLv})",
                    $"세분화 메시 미리 생성 ({manualTargetLv}단계)");
                var canRun = comp.targetMesh != null && comp.targetMesh.sharedMesh != null && comp.stretchMask != null;
                _preSubdivNowBtn.SetEnabled(canRun);
            }

            var hasPreSubdiv = tess.preSubdividedOriginalMesh != null &&
                               comp.targetMesh != null &&
                               comp.targetMesh.sharedMesh == tess.preSubdividedMeshAsset;
            _restoreOrigMeshBtn?.EnableInClassList("sps-hidden", tess.preSubdividedOriginalMesh == null);

            var shapeCount = comp.targetMesh != null && comp.targetMesh.sharedMesh != null
                ? comp.targetMesh.sharedMesh.blendShapeCount
                : 0;
            if (hasPreSubdiv)
            {
                var origV = tess.preSubdividedOriginalMesh.vertexCount;
                var newV = tess.preSubdividedMeshAsset.vertexCount;
                _pathBSubdivNote.text = T(
                    $"✓ 预细分已生效（{origV:N0} → {newV:N0} 顶点）",
                    $"✓ 事前細分化適用済（{origV:N0} → {newV:N0} 頂点）",
                    $"✓ Pre-subdivided ({origV:N0} → {newV:N0} verts)",
                    $"✓ 사전 세분화 적용됨 ({origV:N0} → {newV:N0} 정점)");
                _pathBSubdivNote.RemoveFromClassList("sps-hidden");
            }
            else if (shapeCount > 60)
            {
                _pathBSubdivNote.text = T(
                    $"⚠ 形态键 {shapeCount} 个（>60），请点上方「提前生成细分网格」",
                    $"⚠ SK {shapeCount}個 (>60) のため「事前細分化メッシュ生成」を推奨",
                    $"⚠ {shapeCount} BlendShapes (>60): use Pre-Subdivide Mesh above",
                    $"⚠ 블렌드셰이프 {shapeCount}개 (>60): 위 사전 세분화 버튼 권장");
                _pathBSubdivNote.RemoveFromClassList("sps-hidden");
            }
            else
            {
                _pathBSubdivNote.AddToClassList("sps-hidden");
            }

            SetSlider(_slMaxTess, _lbMaxTess, tess.maxTessellationFactor, v => $"{v:F1}x");
            SetSlider(_slPhong, _lbPhong, tess.phongSmoothing, v => $"{v * 100f:F0}%");
            _tgSyncOutline.SetValueWithoutNotify(tess.syncOutlinePass);
            _tgSyncShadow.SetValueWithoutNotify(tess.syncShadowCasterPass);

            var pb = comp.physBone ?? new SpsTugPhysBoneSettings();
            SetSlider(_slPbPull, _lbPbPull, pb.pull, v => $"{v:F2}");
            SetSlider(_slPbSpring, _lbPbSpring, pb.spring, v => $"{v:F2}");
            SetSlider(_slPbStiff, _lbPbStiff, pb.stiffness, v => $"{v:F2}");
            SetSlider(_slPbImmobile, _lbPbImmobile, pb.immobile, v => $"{v:F2}");
            _tgFourWayTilt.SetValueWithoutNotify(pb.enableFourWayContactTilt);
            _tiltAngleWrap.EnableInClassList("sps-hidden", !pb.enableFourWayContactTilt);
            SetSlider(_slMaxTilt, _lbMaxTilt, pb.maxTiltAngle, v => $"{v:F0}°");

            var isRgba = comp.maskChannelMode == SpsTugMaskChannelMode.FourChannelRGBA;
            _maskSingleBtn.EnableInClassList("sps-seg-btn--active", !isRgba);
            _maskRgbaBtn.EnableInClassList("sps-seg-btn--active", isRgba);
            _maskModeDesc?.AddToClassList("sps-hidden");
        }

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

        // ==================================================================
        // 后端描述与导入检测
        // ==================================================================

        private static SpsTugBackendMode ResolveEffectiveBackend(SpsSocketTugComponent comp, out string hint)
        {
            var family = DetectShaderFamily(comp.targetMesh);
            var famLabel = string.IsNullOrEmpty(family) ? T("未知/第三方", "その他", "Third-Party", "기타 셰이더") : family;

            switch (comp.backendMode)
            {
                case SpsTugBackendMode.BuildTimeSubdivBlendShape:
                    hint = T(
                        $"当前：形态键变形 · 零材质改动，兼容 {famLabel}。",
                        $"現在：シェイプキー変形 · マテリアル非改変（{famLabel} 互換）。",
                        $"Active: BlendShape · Zero material changes, compatible with {famLabel}.",
                        $"현재: 블렌드셰이프 변형 · 머티리얼 무변경 ({famLabel} 호환).");
                    return SpsTugBackendMode.BuildTimeSubdivBlendShape;

                case SpsTugBackendMode.GpuShaderTessellation:
                    if (family == "lilToon")
                        hint = LilToonTessShaderGenerator.IsAvailable
                            ? T("✓ 已识别 lilToon：将自动生成同源 GPU 曲面细分着色器，光照与描边完全一致。",
                                "✓ lilToon 検出：同源 GPU 細分化シェーダーを自動生成します。",
                                "✓ lilToon detected: will generate same-source GPU tessellation shader.",
                                "✓ lilToon 감지: 동원 GPU 세분화 셰이더를 자동 생성합니다.")
                            : T("⚠ lilToon 缺少细分变体，建议改用「形态键变形」。",
                                "⚠ lilToon 細分化バリアントが見つかりません。シェイプキー変形を推奨します。",
                                "⚠ lilToon tessellation variant missing; BlendShape mode recommended.",
                                "⚠ lilToon 세분화 변형이 없습니다. 블렌드셰이프 모드를 권장합니다.");
                    else if (family == "Poiyomi")
                        hint = PoiyomiTessShaderGenerator.IsTemplateReady
                            ? T("✓ 已识别 Poiyomi：将自动生成同源 GPU 曲面细分着色器（兼容锁定/解锁材质）。",
                                "✓ Poiyomi 検出：同源 GPU 細分化シェーダーを自動生成します（Locked/Unlocked 両対応）。",
                                "✓ Poiyomi detected: will generate same-source GPU tessellation shader (Locked & Unlocked).",
                                "✓ Poiyomi 감지: 동원 GPU 세분화 셰이더를 자동 생성합니다 (잠금/해제 모두 호환).")
                            : T("⚠ 缺少 Poiyomi 细分模板，建议改用「形态键变形」。",
                                "⚠ Poiyomi テンプレートが見つかりません。シェイプキー変形を推奨します。",
                                "⚠ Poiyomi template missing; BlendShape mode recommended.",
                                "⚠ Poiyomi 템플릿이 없습니다. 블렌드셰이프 모드를 권장합니다.");
                    else if (family == "Unity Built-in")
                        hint = T("✓ 已识别 Unity 内置材质：将使用独立 GPU 曲面细分着色器。",
                                 "✓ Unity 標準マテリアル検出：独立 GPU 細分化シェーダーを使用します。",
                                 "✓ Unity Built-in shader detected: will use standalone GPU tessellation.",
                                 "✓ Unity 기본 셰이더 감지: 독립 GPU 세분화 셰이더를 사용합니다.");
                    else
                        hint = T("⚠ 第三方着色器强开 GPU 细分外观为近似还原；如有色差请切回「形态键变形」。",
                                 "⚠ 他社シェーダーでの GPU 細分化は近似描画です。色差が出る場合はシェイプキー変形に戻してください。",
                                 "⚠ Forced GPU tessellation on third-party shader uses approximate shading; switch to BlendShape if color shifts.",
                                 "⚠ 타사 셰이더에 GPU 세분화 강제 적용 시 근사 렌더링됩니다. 색 차이가 있으면 블렌드셰이프로 전환하세요.");
                    return SpsTugBackendMode.GpuShaderTessellation;

                case SpsTugBackendMode.ProceduralBonePhysBone:
                    hint = T(
                        "当前：动骨物理回弹 · 生成程序化骨骼与 PhysBone，不改动材质。",
                        "現在：PhysBone 物理揺れ · プロシージャルボーン＋PhysBone 生成（マテリアル非改変）。",
                        "Active: Procedural PhysBone · Generates procedural bone + PhysBone, zero material changes.",
                        "현재: PhysBone 물리 반동 · 프로시저럴 본 및 PhysBone 생성 (머티리얼 무변경).");
                    return SpsTugBackendMode.ProceduralBonePhysBone;

                case SpsTugBackendMode.AutoAggressive:
                    if (family == "lilToon" && LilToonTessShaderGenerator.IsAvailable)
                    {
                        hint = T("✓ 自动优先 GPU：已识别 lilToon，将启用同源 GPU 细分（失败自动回退形态键）。",
                                 "✓ GPU優先：lilToon 同源 GPU 細分化を使用します（失敗時は自動フォールバック）。",
                                 "✓ Prefer GPU: using same-source lilToon GPU tessellation (safe fallback).",
                                 "✓ GPU 우선: lilToon 동원 GPU 세분화 사용 (실패 시 자동 폴백).");
                        return SpsTugBackendMode.GpuShaderTessellation;
                    }
                    if (family == "Poiyomi" && PoiyomiTessShaderGenerator.IsTemplateReady)
                    {
                        hint = T("✓ 自动优先 GPU：已识别 Poiyomi，将启用同源 GPU 细分（失败自动回退形态键）。",
                                 "✓ GPU優先：Poiyomi 同源 GPU 細分化を使用します（失敗時は自動フォールバック）。",
                                 "✓ Prefer GPU: using same-source Poiyomi GPU tessellation (safe fallback).",
                                 "✓ GPU 우선: Poiyomi 동원 GPU 세분화 사용 (실패 시 자동 폴백).");
                        return SpsTugBackendMode.GpuShaderTessellation;
                    }
                    if (family == "Unity Built-in")
                    {
                        hint = T("✓ 自动优先 GPU：已识别内置材质，将启用 GPU 曲面细分。",
                                 "✓ GPU優先：標準マテリアルに GPU 細分化を使用します。",
                                 "✓ Prefer GPU: using GPU tessellation on built-in material.",
                                 "✓ GPU 우선: 기본 머티리얼에 GPU 세분화를 사용합니다.");
                        return SpsTugBackendMode.GpuShaderTessellation;
                    }
                    hint = T($"当前材质为 {famLabel}，将安全回退至「形态键变形」。",
                             $"現在のマテリアル（{famLabel}）のため「シェイプキー変形」へ安全にフォールバックします。",
                             $"Using BlendShape safely for {famLabel}.",
                             $"현재 머티리얼({famLabel})이므로 블렌드셰이프 변형으로 안전하게 폴백합니다.");
                    return SpsTugBackendMode.BuildTimeSubdivBlendShape;

                default: // Auto
                    if (family == "Unity Built-in")
                    {
                        hint = T("自动选择：已识别内置材质，将启用「GPU 实时细分」。",
                                 "自動選択：標準マテリアルを検出、「GPU 細分化」を使用します。",
                                 "Auto: Unity Built-in detected, using GPU Tessellation.",
                                 "자동 선택: 기본 머티리얼 감지, GPU 세분화를 사용합니다.");
                        return SpsTugBackendMode.GpuShaderTessellation;
                    }
                    hint = string.IsNullOrEmpty(family)
                        ? T("自动选择：将采用零材质风险的「形态键变形」。",
                            "自動選択：マテリアル非改変の「シェイプキー変形」を使用します。",
                            "Auto: using shader-safe BlendShape mode.",
                            "자동 선택: 머티리얼 무변경 블렌드셰이프 변형을 사용합니다.")
                        : T($"自动选择：已识别 {family}，默认走零材质改动的「形态键变形」（可勾选上方优先 GPU）。",
                            $"自動選択：{family} 検出、標準では「シェイプキー変形」を使用（上で GPU 優先に変更可）。",
                            $"Auto: {family} detected, using shader-safe BlendShape (check above to prefer GPU).",
                            $"자동 선택: {family} 감지, 기본 블렌드셰이프 변형 사용 (위에서 GPU 우선 선택 가능).");
                    return SpsTugBackendMode.BuildTimeSubdivBlendShape;
            }
        }

        private static string DescribeActiveEngineSummary(SpsSocketTugComponent comp)
        {
            var effective = ResolveEffectiveBackend(comp, out _);
            var family = DetectShaderFamily(comp.targetMesh);
            var famText = string.IsNullOrEmpty(family) ? string.Empty : $" · {family}";
            var prefix = T("引擎：", "エンジン：", "Engine: ", "엔진: ");

            switch (effective)
            {
                case SpsTugBackendMode.GpuShaderTessellation:
                    return prefix + T("GPU 实时细分", "GPU 細分化", "GPU Tessellation", "GPU 세분화") + famText;
                case SpsTugBackendMode.ProceduralBonePhysBone:
                    return prefix + T("动骨物理回弹", "PhysBone 物理", "PhysBone", "PhysBone 물리") + famText;
                default:
                    return prefix + T("形态键变形", "シェイプキー", "BlendShape", "블렌드셰이프") + famText;
            }
        }

        private static string DetectShaderFamily(SkinnedMeshRenderer renderer)
        {
            if (renderer == null || renderer.sharedMaterials == null) return null;
            foreach (var mat in renderer.sharedMaterials)
            {
                if (mat == null || mat.shader == null) continue;
                if (SpsTugShaderLibrary.IsLilToon(mat.shader)) return "lilToon";
                if (SpsTugShaderLibrary.IsPoiyomi(mat.shader)) return "Poiyomi";
                if (SpsTugShaderLibrary.IsUnityBuiltin(mat.shader)) return "Unity Built-in";
            }
            return null;
        }

        private static bool TryInspectMaskImport(Texture2D texture, out bool sRgb, out bool compressed, out bool mipmap)
        {
            sRgb = compressed = mipmap = false;
            if (texture == null) return false;
            var assetPath = AssetDatabase.GetAssetPath(texture);
            if (string.IsNullOrEmpty(assetPath)) return false;
            var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (importer == null) return false;

            sRgb = importer.sRGBTexture;
            compressed = importer.textureCompression != TextureImporterCompression.Uncompressed;
            mipmap = importer.mipmapEnabled;
            return true;
        }
    }
}
