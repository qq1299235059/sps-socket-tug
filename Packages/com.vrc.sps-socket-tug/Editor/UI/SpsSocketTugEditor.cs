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
    public sealed partial class SpsSocketTugEditor : UnityEditor.Editor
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

    }
}
