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
    /// SPS Socket Tug v1.0 现代化 UI Toolkit 自定义 Inspector。
    /// 分层清晰：顶部状态横幅 → 四大功能页签（基础配置 / 手感曲线 / 包裹联动 / 渲染后端），
    /// 结合 Painter2D 实时曲线图解、真数学 Scene 细分预览、可搜索形态键选择器与一键手感预设。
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

        private int _activeTab;
        private float _previewStretch = 0.65f;
        private bool _showHeatmap = true;
        private bool _showDeformation = true;
        private bool _showSubdivided;
        private bool _showAxisMarkers = true;
        private MaskChannelPreviewElement.ChannelView _maskChannelView = MaskChannelPreviewElement.ChannelView.All;

        private SpsTugScenePreview _preview;
        private bool _suppressCallbacks;

        // 根与动态刷新引用
        private VisualElement _root;
        private Label _statusPill;
        private Label _heroSub;
        private VisualElement _alertBox;
        private Label _alertText;
        private VisualElement _alertActions;

        private readonly Button[] _tabButtons = new Button[4];
        private readonly VisualElement[] _tabPages = new VisualElement[4];

        // Tab 0: 基础配置 & 预览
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

        // Tab 1: 拉扯手感
        private PullLifecycleDiagram _lifecycleDiagram;
        private CurveAndBounceDiagram _curvesDiagram;
        private Slider _slMaxPull, _slPullStart, _slLatchEnter, _slFalloff;
        private Label _lbMaxPull, _lbPullStart, _lbLatchEnter, _lbFalloff;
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

        // Tab 2: 菜单与适配
        private Toggle _tgSystemToggle, _tgSystemDefaultOn;
        private VisualElement _systemToggleBody;
        private TextField _tfMenuFolder, _tfToggleParam, _tfWrapParam;
        private ObjectField _ofMenuInstallTarget;
        private Toggle _tgWrapWheel, _tgPlugFitScale, _tgPreTug;
        private VisualElement _wrapWheelBody, _plugFitScaleBody, _shapeOptionsBody, _preTugAutoBody, _preTugFixedWeightRow, _wheelMaxWeightRow;
        private Button _preTugPickerBtn;
        private Slider _slWheelDefault, _slPlugFitMinScale, _slWrapWheelMax, _slPreTugWeight, _slPreTugLead, _slPreTugDur;
        private Label _lbWheelDefault, _lbPlugFitMinScale, _lbWrapWheelMax, _lbPreTugWeight, _lbPreTugLead, _lbPreTugDur;
        private VisualElement _extraListContainer;

        // Tab 3: 渲染后端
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
                Debug.LogWarning("[SPS Socket Tug] 场景预览初始化失败：" + e.Message);
            }
        }

        private void OnDisable()
        {
            if (_preview != null)
            {
                _preview.Dispose();
                _preview = null;
            }
        }

        public override VisualElement CreateInspectorGUI()
        {
            _root = new VisualElement();
            _root.AddToClassList("sps-root");
            SpsTugUIBind.ApplyTheme(_root);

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

            // 监听 Undo / 外部修改（如 Mask Baker 赋值或 Reset）
            _root.TrackSerializedObjectValue(serializedObject, _ =>
            {
                RefreshAllFromComponent();
                if (_preview != null) _preview.Invalidate();
                SceneView.RepaintAll();
            });

            // 定期同步场景预览统计（首次渲染后更新面数/提示）
            _root.schedule.Execute(RefreshPreviewStatusOnly).Every(350);

            return _root;
        }

        // ==================================================================
        // 顶部 Hero 状态横幅 & 紧凑诊断提示条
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
            var ver = new Label("v1.0");
            ver.AddToClassList("sps-version-pill");
            titleGroup.Add(title);
            titleGroup.Add(ver);

            _statusPill = new Label("● 检查中");
            _statusPill.AddToClassList("sps-status-pill");

            top.Add(titleGroup);
            top.Add(_statusPill);

            _heroSub = new Label();
            _heroSub.AddToClassList("sps-hero-sub");

            hero.Add(top);
            hero.Add(_heroSub);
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

            string[] labels = { "基础设置", "拉扯手感", "菜单与适配", "变形模式" };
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
        // Tab 0: 基础设置 + 快捷预设 + Scene 实时预览
        // ==================================================================

        private VisualElement BuildSetupAndPreviewTab()
        {
            var page = new VisualElement();

            // ---- 卡片 1：基础绑定 ----
            var card = CreateCard("基础绑定");

            // ① Socket
            var sockBlock = new VisualElement();
            sockBlock.AddToClassList("sps-slot-block");
            sockBlock.Add(CreateSlotHeader("① SPS 插槽", string.Empty));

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
                text = "选择 ▾",
                tooltip = "从当前 Avatar 中选择 VRCFury SPS Socket"
            };
            pickSocketBtn.AddToClassList("sps-btn");

            var focusBtn = new Button(() => FocusSocket(FirstComponent))
            {
                text = "定位",
                tooltip = "在 Scene 视图中聚焦到当前插槽"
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
            var meshHeader = CreateSlotHeader("② 皮肤网格", string.Empty, out _meshMetaLabel);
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
                text = "自动找 Body",
                tooltip = "自动查找 Avatar 的身体蒙皮网格"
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
            var subLbl = new Label("作用材质槽");
            subLbl.AddToClassList("sps-slot-meta");

            var subSeg = new VisualElement();
            subSeg.AddToClassList("sps-seg-group");
            subSeg.style.width = 112;
            _submeshAutoBtn = new Button(() => SetSubmeshAuto(true)) { text = "自动" };
            _submeshAutoBtn.AddToClassList("sps-seg-btn");
            _submeshManualBtn = new Button(() => SetSubmeshAuto(false)) { text = "手动" };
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

            // ③ Stretch Mask + 缩略图预览 + 绘制规范入口
            var maskBlock = new VisualElement();
            maskBlock.AddToClassList("sps-slot-block");
            maskBlock.Add(CreateSlotHeader("③ 拉扯区域遮罩", string.Empty, out _maskMetaLabel));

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
            maskTools.AddToClassList("sps-row-spread");
            maskTools.style.marginTop = 6;

            _maskChanSeg = new VisualElement();
            _maskChanSeg.AddToClassList("sps-seg-group");
            _maskChanSeg.style.width = 124;
            _maskChanSeg.style.marginRight = 6;
            string[] chanLabels = { "综合", "R", "G", "B" };
            for (var i = 0; i < 4; i++)
            {
                var view = (MaskChannelPreviewElement.ChannelView)i;
                var btn = new Button(() => SetMaskChannelView(view)) { text = chanLabels[i] };
                btn.AddToClassList("sps-seg-btn");
                _maskChanBtns[i] = btn;
                _maskChanSeg.Add(btn);
            }

            var guideBtn = new Button(() => SpsMaskGuideWindow.OpenFor(FirstComponent))
            {
                text = "绘制规范...",
                tooltip = "查看黑白灰度 / RGBA 遮罩的 UV0 绘制规范与导入要求"
            };
            guideBtn.AddToClassList("sps-btn");
            guideBtn.style.marginLeft = 0;
            guideBtn.style.flexGrow = 1;

            maskTools.Add(_maskChanSeg);
            maskTools.Add(guideBtn);
            maskRight.Add(maskTools);

            maskRow.Add(maskRight);
            maskBlock.Add(maskRow);
            card.Add(maskBlock);

            // 底部自动填充
            var autoFillBtn = new Button(AutoFillFromThisObject)
            {
                text = "自动填充插槽与网格",
                tooltip = "自动匹配物体层级中的 SPS Socket 与 Body 蒙皮网格"
            };
            autoFillBtn.AddToClassList("sps-btn");
            autoFillBtn.style.marginLeft = 0;
            autoFillBtn.style.height = 24;
            card.Add(autoFillBtn);

            page.Add(card);

            // ---- 卡片 2：模型预设导出与导入 ----
            var presetCard = CreateCard("模型预设（导出 / 导入）");
            var ioRow = new VisualElement();
            ioRow.AddToClassList("sps-row");

            var exportPresetBtn = new Button(() => SpsTugPresetUtil.ExportWithDialog(FirstComponent))
            {
                text = "导出预设 (.spstug)...",
                tooltip = "将当前全部参数与遮罩贴图无损打包为单个 .spstug 文件，方便分发给其他用户或模型"
            };
            exportPresetBtn.AddToClassList("sps-btn");
            exportPresetBtn.style.marginLeft = 0;
            exportPresetBtn.style.flexGrow = 1;

            var importPresetBtn = new Button(RunImportPreset)
            {
                text = "导入预设 (.spstug)...",
                tooltip = "导入他人的 .spstug 预设文件，自动解包遮罩并应用全部参数（支持 Ctrl+Z 撤销）"
            };
            importPresetBtn.AddToClassList("sps-btn");
            importPresetBtn.style.flexGrow = 1;

            ioRow.Add(exportPresetBtn);
            ioRow.Add(importPresetBtn);
            presetCard.Add(ioRow);

            page.Add(presetCard);

            // ---- 卡片 3：Scene 实时预览 ----
            var prevCard = CreateCard("Scene 实时预览");

            prevCard.Add(SpsTugUIBind.CreateLabeledSlider(
                "预览拔出进度",
                "拖动滑杆在 Scene 视图实时预览拉出变形、细分网格与联动形态键（不修改资产）",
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

            // 快捷拉出档位
            var quickStretchRow = new VisualElement();
            quickStretchRow.AddToClassList("sps-row");
            quickStretchRow.style.marginBottom = 8;
            quickStretchRow.Add(CreateStretchPresetBtn("0% 静止", 0f));
            quickStretchRow.Add(CreateStretchPresetBtn("50% 半拉", 0.5f));
            quickStretchRow.Add(CreateStretchPresetBtn("100% 满拉", 1f));
            prevCard.Add(quickStretchRow);

            // 预览图层切换 Chips
            var chips = new VisualElement();
            chips.AddToClassList("sps-action-row");
            chips.style.marginTop = 0;

            _chipHeatmap = CreateToggleChip("热力图", "在模型上显示遮罩权重分布（红=拉扯 蓝=细分）", _showHeatmap, v =>
            {
                _showHeatmap = v;
                SessionState.SetBool(HeatPrefKey, v);
                SyncPreviewFlags();
            });
            _chipDeform = CreateToggleChip("变形线框", "绘制与最终导出效果一致的拉出变形线框", _showDeformation, v =>
            {
                _showDeformation = v;
                SessionState.SetBool(DeformPrefKey, v);
                SyncPreviewFlags();
            });
            _chipSubdiv = CreateToggleChip("细分网格", "按当前细分设置显示加密后的线框结果", _showSubdivided, v =>
            {
                _showSubdivided = v;
                SessionState.SetBool(SubdivPrefKey, v);
                SyncPreviewFlags();
                RefreshPreviewStatusOnly();
            });
            _chipAxis = CreateToggleChip("距离标尺", "显示激活 / 预张开 / 起拉 / 弹回的 3D 刻度", _showAxisMarkers, v =>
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
            }) { text = "刷新预览" };
            refreshPrevBtn.AddToClassList("sps-btn");
            refreshPrevBtn.style.marginLeft = 0;
            refreshPrevBtn.style.marginTop = 8;
            prevCard.Add(refreshPrevBtn);

            page.Add(prevCard);
            return page;
        }

        // ==================================================================
        // Tab 1: 拉扯手感（可视化示意图 + 参数调节 + 跟随拉扯的形态键）
        // ==================================================================

        private VisualElement BuildFeelCurveTab()
        {
            var page = new VisualElement();

            // ---- 可视化图解 1：深度阶段轴 ----
            var lifeBox = new VisualElement();
            lifeBox.AddToClassList("sps-diagram-box");
            var lifeTitle = new Label("拔出阶段示意图（深入 ← 入口 0mm → 拉出）");
            lifeTitle.AddToClassList("sps-diagram-title");
            _lifecycleDiagram = new PullLifecycleDiagram();

            var legend1 = new VisualElement();
            legend1.AddToClassList("sps-legend-row");
            legend1.Add(SpsTugUIBind.CreateLegendDot(new Color(0.26f, 0.82f, 1f), "激活"));
            legend1.Add(SpsTugUIBind.CreateLegendDot(new Color(0.75f, 0.48f, 1f), "预张开"));
            legend1.Add(SpsTugUIBind.CreateLegendDot(new Color(1f, 0.78f, 0.24f), "起拉"));
            legend1.Add(SpsTugUIBind.CreateLegendDot(new Color(1f, 0.38f, 0.36f), "弹回"));
            legend1.Add(SpsTugUIBind.CreateLegendDot(new Color(1f, 0.94f, 0.45f), "当前预览"));

            lifeBox.Add(lifeTitle);
            lifeBox.Add(_lifecycleDiagram);
            lifeBox.Add(legend1);
            page.Add(lifeBox);

            // ---- 可视化图解 2：形态与回弹 ----
            var curveBox = new VisualElement();
            curveBox.AddToClassList("sps-diagram-box");
            var curveHeader = new VisualElement();
            curveHeader.AddToClassList("sps-row-spread");
            var ctLeft = new Label("拉扯形状");
            ctLeft.AddToClassList("sps-diagram-title");
            var ctRight = new Label("回弹波形");
            ctRight.AddToClassList("sps-diagram-title");
            curveHeader.Add(ctLeft);
            curveHeader.Add(ctRight);
            _curvesDiagram = new CurveAndBounceDiagram();
            curveBox.Add(curveHeader);
            curveBox.Add(_curvesDiagram);
            page.Add(curveBox);

            // ---- 卡片 1：拉扯距离与形状 ----
            var geoCard = CreateCard("拉扯距离与形状");

            geoCard.Add(CreateBoundFloatSlider("最大拉长距离", "皮肤最多可被拉出的长度，超过后立刻脱离弹回（建议 25~80mm）",
                "geometry.maxPullDistance", 0.005f, 0.15f, v => $"{v * 1000f:F1} mm", out _slMaxPull, out _lbMaxPull));
            geoCard.Add(CreateBoundFloatSlider("起拉位置", "拔出经过此深度时开始带出皮肤，负值表示在入口内提前带出",
                "geometry.pullStartDepth", -0.08f, 0.02f, v => $"{v * 1000f:+0.0;-0.0;0.0} mm", out _slPullStart, out _lbPullStart));
            geoCard.Add(CreateBoundFloatSlider("激活所需插入深度", "必须先深入超过此深度，拔出时才会拉扯皮肤，防止表面轻蹭误触发",
                "geometry.latchEnterDepth", -0.15f, -0.005f, v => $"{v * 1000f:F1} mm", out _slLatchEnter, out _lbLatchEnter));
            geoCard.Add(CreateBoundFloatSlider("拉扯集中度", "越大越集中拉出入口内圈；越小越平缓带动大片皮肤",
                "geometry.falloffPower", 0.4f, 4.0f, v => $"{v:F2}", out _slFalloff, out _lbFalloff));

            page.Add(geoCard);

            // ---- 卡片 1b：跟随拉扯的形态键 ----
            var extraCard = CreateCard("跟随拉扯的形态键");

            var addBtn = new Button(AddExtraBlendShapeEntry) { text = "+ 添加形态键" };
            addBtn.AddToClassList("sps-btn");
            addBtn.style.marginLeft = 0;
            addBtn.style.marginBottom = 8;
            extraCard.Add(addBtn);

            _extraListContainer = new VisualElement();
            extraCard.Add(_extraListContainer);
            page.Add(extraCard);

            // ---- 卡片 2：速度反馈与弹回 ----
            var dynCard = CreateCard("速度反馈与弹回");

            _tgVelocityFriction = CreateBoundToggle("推入微陷 & 快拔加速", "推入时皮肤轻微内陷，快速拔出时额外拉长（零额外动画层）",
                "dynamics.enableVelocityFriction");
            dynCard.Add(_tgVelocityFriction);

            _velocityGroup = new VisualElement();
            _velocityGroup.style.marginTop = 4;
            _velocityGroup.Add(CreateBoundFloatSlider("推入内陷幅度", "向内推进时皮肤随之轻微凹陷的程度",
                "dynamics.pushInStrength", 0f, 1f, v => $"{v * 100f:F0}%", out _slPushIn, out _lbPushIn));
            _velocityGroup.Add(CreateBoundFloatSlider("快拔额外拉长", "快速拔出时叠加的额外拉扯长度",
                "dynamics.velocityPullBoost", 0f, 0.06f, v => $"{v * 1000f:F1} mm", out _slVelBoost, out _lbVelBoost));
            _velocityGroup.Add(CreateBoundFloatSlider("速度响应平滑", "数值越大过渡越丝滑，越小响应越跟手",
                "dynamics.velocitySmoothing", 0.02f, 0.5f, v => $"{v:F2} 秒", out _slVelSmooth, out _lbVelSmooth));
            dynCard.Add(_velocityGroup);

            var div = new VisualElement();
            div.AddToClassList("sps-divider");
            dynCard.Add(div);

            dynCard.Add(CreateBoundFloatSlider("脱钩弹回耗时", "超过最大拉长距离脱离后，皮肤弹回原位的时间",
                "dynamics.snapBackDuration", 0.03f, 0.40f, v => $"{v:F2} 秒", out _slSnapDur, out _lbSnapDur));
            dynCard.Add(CreateBoundFloatSlider("回弹果冻抖动", "弹回原位时的向内过冲抖动幅度（0% = 平滑归位）",
                "dynamics.snapOvershootBounce", 0f, 0.8f, v => $"{v * 100f:F0}%", out _slSnapBounce, out _lbSnapBounce));

            page.Add(dynCard);

            // ---- 折叠卡片 3：进阶设置 ----
            var advCard = new VisualElement();
            advCard.AddToClassList("sps-card");
            var fold = new Foldout { text = "进阶：粗细适配与方向修正", value = false };
            fold.AddToClassList("sps-foldout");

            _tgScaleByRadius = CreateBoundToggle("按物体粗细缩放拉扯幅度", "避免很细的物体触发过大的拉扯变形", "geometry.scaleByPlugRadius");
            fold.Add(_tgScaleByRadius);
            _refRadiusRow = CreateBoundFloatSlider("标准粗细参考半径", "达到 100% 设定拉扯幅度所对应的物体半径",
                "geometry.referencePlugRadius", 0.005f, 0.08f, v => $"{v * 1000f:F1} mm", out _slRefRadius, out _lbRefRadius);
            fold.Add(_refRadiusRow);

            var div2 = new VisualElement();
            div2.AddToClassList("sps-divider");
            fold.Add(div2);

            _tgAutoPolarity = CreateBoundToggle("自动判断向外方向", "推荐开启，自动避免插槽旋转 180° 导致的反向内凹",
                "geometry.autoDetectAxisPolarity");
            _tgInvertAxis = CreateBoundToggle("反转拉扯方向", "若预览或实际拉扯方向相反，勾选此项即可翻转",
                "geometry.invertOutwardAxis");
            _tgOverrideAxis = CreateBoundToggle("手动微调位置与朝向", "开启后可自定义局部空间偏移与向外轴向",
                "geometry.overrideSocketAxis");
            fold.Add(_tgAutoPolarity);
            fold.Add(_tgInvertAxis);
            fold.Add(_tgOverrideAxis);

            _overrideAxisGroup = new VisualElement();
            _vfOriginOffset = new Vector3Field("原点偏移");
            _vfOriginOffset.RegisterValueChangedCallback(evt =>
            {
                if (!_suppressCallbacks) ApplyVector3ToAll("geometry.localOriginOffset", evt.newValue);
            });
            _vfOutwardAxis = new Vector3Field("向外轴向");
            _vfOutwardAxis.RegisterValueChangedCallback(evt =>
            {
                if (!_suppressCallbacks) ApplyVector3ToAll("geometry.localOutwardAxis", evt.newValue);
            });
            _overrideAxisGroup.Add(_vfOriginOffset);
            _overrideAxisGroup.Add(_vfOutwardAxis);
            fold.Add(_overrideAxisGroup);

            advCard.Add(fold);
            page.Add(advCard);

            return page;
        }

        // ==================================================================
        // Tab 2: 菜单与适配（游戏内总开关 + Plug 粗细适配轮盘 + MA 菜单兼容）
        // ==================================================================

        private VisualElement BuildWrapBlendShapesTab()
        {
            var page = new VisualElement();

            // ---- 卡片 1：游戏内总开关与 MA 菜单 ----
            var sysCard = CreateCard("游戏内总开关与菜单位置");

            _tgSystemToggle = CreateBoundToggle("生成游戏内拉扯总开关", "在 VRChat 表达式菜单添加开关（占 1 bit）；关闭后所有拉扯变形与形态键立即归零",
                "blendShapes.enableSystemToggle");
            sysCard.Add(_tgSystemToggle);

            _systemToggleBody = new VisualElement();
            _systemToggleBody.style.marginTop = 4;
            _tgSystemDefaultOn = CreateBoundToggle("进入世界默认开启", "勾选则进图即生效；取消则需手动打开",
                "blendShapes.systemToggleDefaultOn");
            _systemToggleBody.Add(_tgSystemDefaultOn);
            sysCard.Add(_systemToggleBody);

            var divMenu = new VisualElement();
            divMenu.AddToClassList("sps-divider");
            sysCard.Add(divMenu);

            _tfMenuFolder = new TextField("子菜单名称");
            _tfMenuFolder.tooltip = "开关与轮盘同时启用时自动收纳进该子菜单；留空则直接平铺进目标菜单";
            _tfMenuFolder.style.marginBottom = 6;
            _tfMenuFolder.RegisterValueChangedCallback(evt =>
            {
                if (!_suppressCallbacks) ApplyStringToAll("blendShapes.menuFolderName", evt.newValue);
            });
            sysCard.Add(_tfMenuFolder);

            _ofMenuInstallTarget = new ObjectField("MA 安装目标菜单")
            {
                objectType = typeof(VRCExpressionsMenu),
                allowSceneObjects = false,
                tooltip = "可选：拖入目标 VRCExpressionsMenu 资产（与 Modular Avatar Menu Installer 一致）；留空则自动挂入父级 MA 菜单或 Avatar 根菜单"
            };
            _ofMenuInstallTarget.RegisterValueChangedCallback(evt =>
            {
                if (!_suppressCallbacks) ApplyObjectRefToAll("blendShapes.menuInstallTarget", evt.newValue);
            });
            sysCard.Add(_ofMenuInstallTarget);

            var maNote = new Label("自动适配 Modular Avatar：放到 MA Menu Group / 子菜单下会自动并入，留空则自动安装到根菜单。");
            maNote.AddToClassList("sps-hint-badge");
            sysCard.Add(maNote);

            var paramFold = new Foldout { text = "自定义同步参数名", value = false };
            paramFold.AddToClassList("sps-foldout");
            paramFold.style.marginTop = 6;

            _tfToggleParam = new TextField("总开关参数名 (1 bit)");
            _tfToggleParam.style.marginBottom = 4;
            _tfToggleParam.RegisterValueChangedCallback(evt =>
            {
                if (!_suppressCallbacks) ApplyStringToAll("blendShapes.systemToggleParameter", evt.newValue);
            });
            _tfWrapParam = new TextField("粗细轮盘参数名 (8 bits)");
            _tfWrapParam.RegisterValueChangedCallback(evt =>
            {
                if (!_suppressCallbacks) ApplyStringToAll("blendShapes.wrapWheelParameter", evt.newValue);
            });
            paramFold.Add(_tfToggleParam);
            paramFold.Add(_tfWrapParam);
            sysCard.Add(paramFold);

            page.Add(sysCard);

            // ---- 卡片 2：Plug 粗细适配轮盘 ----
            var wheelCard = CreateCard("Plug 粗细适配轮盘");

            _tgWrapWheel = CreateBoundToggle("启用 Plug 粗细适配轮盘", "生成 0~100% 游戏内轮盘，实时适配不同粗细的 Plug（调整口径形态键并同步缩放拉扯幅度）",
                "blendShapes.enableWrapWheel");
            wheelCard.Add(_tgWrapWheel);

            _wrapWheelBody = new VisualElement();
            _wrapWheelBody.style.marginTop = 6;

            _wrapWheelBody.Add(CreateBoundFloatSlider("轮盘默认刻度", "进入世界时的默认粗细档位（0% 最细 · 50% 标准 · 100% 最粗）",
                "blendShapes.wrapWheelDefaultValue", 0f, 1f, v => $"{v * 100f:F0}%", out _slWheelDefault, out _lbWheelDefault));

            _tgPlugFitScale = CreateBoundToggle("同步按粗细缩放拉扯幅度", "轮盘调细时减小拉扯幅度/Shader 半径，调粗时加大拉扯幅度",
                "blendShapes.plugFitScalePull");
            _wrapWheelBody.Add(_tgPlugFitScale);

            _plugFitScaleBody = new VisualElement();
            _plugFitScaleBody.style.marginTop = 4;
            _plugFitScaleBody.Add(CreateBoundFloatSlider("最细时保留幅度", "轮盘调到 0% 时保留的最小拉扯幅度（100% 时为完整幅度）",
                "blendShapes.plugFitMinPullScale", 0.1f, 1.0f, v => $"{v * 100f:F0}%", out _slPlugFitMinScale, out _lbPlugFitMinScale));
            _wrapWheelBody.Add(_plugFitScaleBody);

            wheelCard.Add(_wrapWheelBody);

            var divShape = new VisualElement();
            divShape.AddToClassList("sps-divider");
            wheelCard.Add(divShape);

            // 口径适配形态键（可与轮盘联动，也可单独作为拔出前自动张开）
            wheelCard.Add(CreateSlotHeader("口径适配形态键（可选）", "如张嘴 / 扩张"));

            var pickRow = new VisualElement();
            pickRow.AddToClassList("sps-row");
            pickRow.style.marginBottom = 8;
            _preTugPickerBtn = new Button(OpenPreTugBlendShapePicker) { text = "点击选择形态键..." };
            _preTugPickerBtn.AddToClassList("sps-picker-btn");

            var clearShapeBtn = new Button(() => ApplyStringToAll("blendShapes.preTugBlendShapeName", string.Empty))
            {
                text = "×",
                tooltip = "清除口径适配形态键"
            };
            clearShapeBtn.AddToClassList("sps-btn-danger");

            pickRow.Add(_preTugPickerBtn);
            pickRow.Add(clearShapeBtn);
            wheelCard.Add(pickRow);

            _shapeOptionsBody = new VisualElement();

            _wheelMaxWeightRow = CreateBoundFloatSlider("轮盘满格形态键权重", "轮盘调到 100%（最粗）时该形态键达到的最大权重",
                "blendShapes.wrapWheelMaxWeight", 0f, 100f, v => $"{v:F0}%", out _slWrapWheelMax, out _lbWrapWheelMax);
            _shapeOptionsBody.Add(_wheelMaxWeightRow);

            _tgPreTug = CreateBoundToggle("仅在插入/拔出时自动张开", "关闭：转动轮盘立刻实时预览口径大小；开启：平时保持归零，仅插入拔出时按轮盘刻度张开",
                "blendShapes.enablePreTugBlendShape");
            _shapeOptionsBody.Add(_tgPreTug);

            _preTugAutoBody = new VisualElement();
            _preTugAutoBody.style.marginTop = 4;

            _preTugFixedWeightRow = CreateBoundFloatSlider("自动张开权重", "未启用轮盘时，触发自动张开的目标权重",
                "blendShapes.preTugTargetWeight", 0f, 100f, v => $"{v:F0}%", out _slPreTugWeight, out _lbPreTugWeight);
            _preTugAutoBody.Add(_preTugFixedWeightRow);

            _preTugAutoBody.Add(CreateBoundFloatSlider("提前触发位置", "略早于起拉位置（默认 -20mm），实现先张开再拉扯",
                "blendShapes.preTugLeadDepth", -0.08f, 0.02f, v => $"{v * 1000f:+0.0;-0.0;0.0} mm", out _slPreTugLead, out _lbPreTugLead));
            _preTugAutoBody.Add(CreateBoundFloatSlider("过渡耗时", "从 0 推到目标权重的时间（0 秒表示瞬切）",
                "blendShapes.preTugBlendDuration", 0f, 0.5f, v => $"{v:F2} 秒", out _slPreTugDur, out _lbPreTugDur));

            _shapeOptionsBody.Add(_preTugAutoBody);
            wheelCard.Add(_shapeOptionsBody);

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
            var modeCard = CreateCard("变形实现方式");

            var grid = new VisualElement();
            grid.AddToClassList("sps-mode-grid");

            _modeCards[0] = CreateModeCard("自动选择 (推荐)", "按材质自动匹配最稳妥的方案", SpsTugBackendMode.Auto);
            _modeCards[1] = CreateModeCard("形态键变形", "不改动材质，100% 兼容任意着色器", SpsTugBackendMode.BuildTimeSubdivBlendShape);
            _modeCards[2] = CreateModeCard("GPU 实时细分", "拉扯最丝滑，同源支持 lilToon / Poiyomi", SpsTugBackendMode.GpuShaderTessellation);
            _modeCards[3] = CreateModeCard("动骨物理回弹", "生成 PhysBone 骨骼，真实物理晃动", SpsTugBackendMode.ProceduralBonePhysBone);

            for (var i = 0; i < 4; i++) grid.Add(_modeCards[i]);
            modeCard.Add(grid);

            _tgAutoAggressive = new Toggle("优先使用 GPU 细分（lilToon / Poiyomi）")
            {
                tooltip = "识别到 lilToon 或 Poiyomi 材质时自动走同源 GPU 曲面细分，失败时自动回退为形态键变形"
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
            _pathBCard = CreateCard("网格局部预细分（形态键 / 动骨通用）");
            var subdivHeader = CreateSlotHeader("细分阶数", "1阶=×4 · 2阶=×16 · 3阶=×64");
            _pathBCard.Add(subdivHeader);

            var subdivSeg = new VisualElement();
            subdivSeg.AddToClassList("sps-seg-group");
            string[] lvLabels = { "关闭", "1 阶", "2 阶", "3 阶" };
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
                text = "提前生成细分网格",
                tooltip = "立即在编辑期按遮罩生成并保存无裂缝局部细分网格资产（保留全部形态键与原始法线），避免上传构建期耗时，形态键与动骨模式均可直接享用高密网格"
            };
            _preSubdivNowBtn.AddToClassList("sps-btn-primary");
            _preSubdivNowBtn.style.flexGrow = 1;

            _restoreOrigMeshBtn = new Button(RunRestoreOriginalMesh)
            {
                text = "还原原始网格",
                tooltip = "一键切回细分前的原始 FBX 网格"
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
            _pathACard = CreateCard("GPU 细分与画质同步");
            _pathACard.Add(CreateBoundFloatSlider("细分密度", "DX11 硬件曲面细分倍率（推荐 8x ~ 16x，静止时恒为 1x）",
                "tessellation.maxTessellationFactor", 1f, 24f, v => $"{v:F1}x", out _slMaxTess, out _lbMaxTess));
            _pathACard.Add(CreateBoundFloatSlider("边缘圆润度", "拉伸前平滑低模多边形折棱（Phong 平滑）",
                "tessellation.phongSmoothing", 0f, 1f, v => $"{v * 100f:F0}%", out _slPhong, out _lbPhong));
            _tgSyncOutline = CreateBoundToggle("描边同步变形", "让 lilToon / Poiyomi 描边随拉扯同步变形，避免描边错位",
                "tessellation.syncOutlinePass");
            _tgSyncShadow = CreateBoundToggle("阴影同步变形", "让自阴影随拉扯后的新轮廓同步变化",
                "tessellation.syncShadowCasterPass");
            _pathACard.Add(_tgSyncOutline);
            _pathACard.Add(_tgSyncShadow);
            page.Add(_pathACard);

            // ---- 动态卡片 C：动骨 PhysBone 参数 ----
            _pathCCard = CreateCard("动骨物理参数");
            _pathCCard.Add(CreateBoundFloatSlider("回弹速度 (Pull)", "拉扯后恢复原位的速度", "physBone.pull", 0.1f, 1f, v => $"{v:F2}", out _slPbPull, out _lbPbPull));
            _pathCCard.Add(CreateBoundFloatSlider("果冻弹性 (Spring)", "回弹时的颤动幅度", "physBone.spring", 0.1f, 1f, v => $"{v:F2}", out _slPbSpring, out _lbPbSpring));
            _pathCCard.Add(CreateBoundFloatSlider("形状硬度 (Stiffness)", "保持原始轮廓的刚度", "physBone.stiffness", 0f, 1f, v => $"{v:F2}", out _slPbStiff, out _lbPbStiff));
            _pathCCard.Add(CreateBoundFloatSlider("防走动误晃 (Immobile)", "抑制日常跑跳引发的多余晃动", "physBone.immobile", 0f, 1f, v => $"{v:F2}", out _slPbImmobile, out _lbPbImmobile));

            var divPb = new VisualElement();
            divPb.AddToClassList("sps-divider");
            _pathCCard.Add(divPb);

            _tgFourWayTilt = CreateBoundToggle("斜向拔出自动倾斜", "侧向拔出时皮肤朝拔出方向偏转（会新增 4 个本地 Contact）",
                "physBone.enableFourWayContactTilt");
            _pathCCard.Add(_tgFourWayTilt);

            _tiltAngleWrap = new VisualElement();
            _tiltAngleWrap.style.marginTop = 4;
            _tiltAngleWrap.Add(CreateBoundFloatSlider("最大倾斜角", "斜向拔出时允许偏转的最大角度",
                "physBone.maxTiltAngle", 0f, 45f, v => $"{v:F0}°", out _slMaxTilt, out _lbMaxTilt));
            _pathCCard.Add(_tiltAngleWrap);
            page.Add(_pathCCard);

            // ---- 卡片 4：遮罩通道格式 ----
            var maskModeCard = CreateCard("遮罩通道格式");
            var maskSeg = new VisualElement();
            maskSeg.AddToClassList("sps-seg-group");
            _maskSingleBtn = new Button(() => ApplyEnumToAll("maskChannelMode", (int)SpsTugMaskChannelMode.SingleChannelAutoDerive))
            {
                text = "黑白灰度"
            };
            _maskSingleBtn.AddToClassList("sps-seg-btn");
            _maskRgbaBtn = new Button(() => ApplyEnumToAll("maskChannelMode", (int)SpsTugMaskChannelMode.FourChannelRGBA))
            {
                text = "RGBA 四通道"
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
                SetSlider(_slPullStart, _lbPullStart, geo.pullStartDepth, v => $"{v * 1000f:+0.0;-0.0;0.0} mm");
                SetSlider(_slLatchEnter, _lbLatchEnter, geo.latchEnterDepth, v => $"{v * 1000f:F1} mm");
                SetSlider(_slFalloff, _lbFalloff, geo.falloffPower, v => $"{v:F2}");

                _tgVelocityFriction.SetValueWithoutNotify(dyn.enableVelocityFriction);
                _velocityGroup.EnableInClassList("sps-hidden", !dyn.enableVelocityFriction);
                SetSlider(_slPushIn, _lbPushIn, dyn.pushInStrength, v => $"{v * 100f:F0}%");
                SetSlider(_slVelBoost, _lbVelBoost, dyn.velocityPullBoost, v => $"{v * 1000f:F1} mm");
                SetSlider(_slVelSmooth, _lbVelSmooth, dyn.velocitySmoothing, v => $"{v:F2} 秒");
                SetSlider(_slSnapDur, _lbSnapDur, dyn.snapBackDuration, v => $"{v:F2} 秒");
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

                _tgWrapWheel.SetValueWithoutNotify(bs.enableWrapWheel);
                _wrapWheelBody.EnableInClassList("sps-hidden", !bs.enableWrapWheel);
                SetSlider(_slWheelDefault, _lbWheelDefault, bs.wrapWheelDefaultValue, v => $"{v * 100f:F0}%");
                _tgPlugFitScale.SetValueWithoutNotify(bs.plugFitScalePull);
                _plugFitScaleBody.EnableInClassList("sps-hidden", !bs.plugFitScalePull);
                SetSlider(_slPlugFitMinScale, _lbPlugFitMinScale, bs.plugFitMinPullScale, v => $"{v * 100f:F0}%");

                var hasShape = !string.IsNullOrEmpty(bs.preTugBlendShapeName);
                UpdateBlendShapePickerButton(_preTugPickerBtn, comp.targetMesh, bs.preTugBlendShapeName);
                _shapeOptionsBody.EnableInClassList("sps-hidden", !hasShape);
                _wheelMaxWeightRow.EnableInClassList("sps-hidden", !bs.enableWrapWheel);
                SetSlider(_slWrapWheelMax, _lbWrapWheelMax, bs.wrapWheelMaxWeight, v => $"{v:F0}%");

                _tgPreTug.SetValueWithoutNotify(bs.enablePreTugBlendShape);
                _preTugAutoBody.EnableInClassList("sps-hidden", !bs.enablePreTugBlendShape);
                _preTugFixedWeightRow.EnableInClassList("sps-hidden", bs.enableWrapWheel);
                SetSlider(_slPreTugWeight, _lbPreTugWeight, bs.preTugTargetWeight, v => $"{v:F0}%");
                SetSlider(_slPreTugLead, _lbPreTugLead, bs.preTugLeadDepth, v => $"{v * 1000f:+0.0;-0.0;0.0} mm");
                SetSlider(_slPreTugDur, _lbPreTugDur, bs.preTugBlendDuration, v => $"{v:F2} 秒");

                RebuildExtraBlendShapeList(comp);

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
                diag.Error("校验失败：" + e.Message);
            }

            var hasImportIssue = comp.stretchMask != null && TryInspectMaskImport(comp.stretchMask, out var sRgb, out var compTex, out var mip) && (sRgb || compTex || mip);
            var meshUnreadable = comp.targetMesh != null && comp.targetMesh.sharedMesh != null && !comp.targetMesh.sharedMesh.isReadable;

            _statusPill.RemoveFromClassList("sps-status-ready");
            _statusPill.RemoveFromClassList("sps-status-warn");
            _statusPill.RemoveFromClassList("sps-status-error");

            if (diag.HasErrors)
            {
                _statusPill.text = "● 待修复";
                _statusPill.AddToClassList("sps-status-error");
            }
            else if (diag.Warnings.Count > 0 || hasImportIssue)
            {
                _statusPill.text = "● 可构建 · 有建议";
                _statusPill.AddToClassList("sps-status-warn");
            }
            else
            {
                _statusPill.text = "● 已就绪";
                _statusPill.AddToClassList("sps-status-ready");
            }

            _heroSub.text = DescribeActiveEngineSummary(comp);

            // 紧凑告警条 + 一键修复按钮
            _alertActions.Clear();
            var messages = new List<string>();
            if (targets.Length > 1) messages.Add($"多选编辑中（共 {targets.Length} 个组件），参数修改将同步应用。");
            foreach (var err in diag.Errors) messages.Add("✗ " + err);
            foreach (var warn in diag.Warnings) messages.Add("! " + warn);
            if (hasImportIssue && diag.Warnings.Count == 0)
            {
                messages.Add("i 遮罩贴图开启了 sRGB / 压缩 / Mipmap，建议点击下方按钮一键优化导入设置。");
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
                AddAlertAction("自动找 Body", AutoLocateBody);
            if (SpsTugSocketResolver.ResolveSocketComponent(comp) == null)
                AddAlertAction("选择 Socket ▾", () => ShowSocketMenu(comp));
            if (comp.stretchMask == null)
                AddAlertAction("查看遮罩绘制规范", () => SpsMaskGuideWindow.OpenFor(comp), true);
            if (meshUnreadable)
                AddAlertAction("开启 Read/Write", () => FixMeshReadWrite(comp.targetMesh.sharedMesh), true);
            if (hasImportIssue)
                AddAlertAction("优化贴图导入", OptimizeMaskImport);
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
                _meshMetaLabel.text = "未指定";
                _submeshRow.AddToClassList("sps-hidden");
                return;
            }

            _meshMetaLabel.text = $"{mesh.name} · {mesh.vertexCount:N0} 顶点 · {mesh.blendShapeCount} 形态键";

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
                var matName = mats != null && i < mats.Length && mats[i] != null ? mats[i].name : "<空材质>";
                var tris = mesh.GetIndexCount(i) / 3u;
                choices.Add($"[{i}] {matName}（{tris:N0} 面）");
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
                _maskMetaLabel.text = "未指定";
            }
            else
            {
                var modeTxt = isRgba ? "RGBA" : "黑白灰度";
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

            // 推断当前 Avatar 实际会执行的后端，动态显隐参数卡片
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
                _preSubdivNowBtn.text = $"提前生成细分网格 ({manualTargetLv} 阶)";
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
                _pathBSubdivNote.text =
                    $"✓ 已启用预细分网格（{tess.preSubdividedOriginalMesh.vertexCount:N0} → {tess.preSubdividedMeshAsset.vertexCount:N0} 顶点，上传构建期零耗时，保留全部 {shapeCount} 个形态键）。";
                _pathBSubdivNote.RemoveFromClassList("sps-hidden");
            }
            else if (effective == SpsTugBackendMode.ProceduralBonePhysBone)
            {
                _pathBSubdivNote.text = "动骨模式推荐点击上方「提前生成细分网格」，一次性加密遮罩区拓扑，让动骨拉伸更圆润且上传零额外耗时。";
                _pathBSubdivNote.RemoveFromClassList("sps-hidden");
            }
            else if (shapeCount > 60)
            {
                _pathBSubdivNote.text = $"网格含 {shapeCount} 个形态键（>60），为防上传卡顿构建期会自动跳过细分；建议点击「提前生成细分网格」预先保存资产。";
                _pathBSubdivNote.RemoveFromClassList("sps-hidden");
            }
            else if (lv == 0)
            {
                _pathBSubdivNote.text = "当前使用原始网格密度；可选择 1~2 阶在构建期自动细分，或点上方按钮提前生成网格资产。";
                _pathBSubdivNote.RemoveFromClassList("sps-hidden");
            }
            else
            {
                _pathBSubdivNote.text = $"构建期将对遮罩过渡带执行 {lv} 阶无裂缝细分（或点击上方按钮提前生成资产以省去每次上传耗时）。";
                _pathBSubdivNote.RemoveFromClassList("sps-hidden");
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
            _maskModeDesc.text = isRgba
                ? "RGBA：R = 拉扯权重 · B = 细分区域 · A = 局部柔软度。"
                : "黑白灰度：纯黑不动、纯白满拉、灰色柔和过渡（推荐）。";
        }

        private void RebuildExtraBlendShapeList(SpsSocketTugComponent comp)
        {
            _extraListContainer.Clear();
            var list = comp.blendShapes != null ? comp.blendShapes.extraBlendShapes : null;
            if (list == null || list.Count == 0)
            {
                var empty = new Label("可添加收口、嘴型或脸颊塑形形态键，随拉出距离自动渐变（Scene 预览实时可见）。");
                empty.AddToClassList("sps-hint-badge");
                _extraListContainer.Add(empty);
                return;
            }

            for (var i = 0; i < list.Count; i++)
            {
                var index = i;
                var entry = list[i] ?? new SpsTugExtraBlendShape();
                var effectiveRenderer = entry.renderer != null ? entry.renderer : comp.targetMesh;

                var item = new VisualElement();
                item.AddToClassList("sps-list-item");

                var topRow = new VisualElement();
                topRow.AddToClassList("sps-row");
                topRow.style.marginBottom = 6;

                var pickerBtn = new Button(() =>
                {
                    var targetSmr = entry.renderer != null ? entry.renderer : FirstComponent?.targetMesh;
                    var capturedIdx = index;
                    SpsBlendShapePickerPopup.Show(
                        topRow.worldBound,
                        targetSmr,
                        entry.blendShapeName,
                        chosen => SetExtraBlendShapeName(capturedIdx, chosen));
                });
                pickerBtn.AddToClassList("sps-picker-btn");
                UpdateBlendShapePickerButton(pickerBtn, effectiveRenderer, entry.blendShapeName);

                var delBtn = new Button(() => RemoveExtraBlendShapeEntry(index)) { text = "×", tooltip = "移除" };
                delBtn.AddToClassList("sps-btn-danger");

                topRow.Add(pickerBtn);
                topRow.Add(delBtn);
                item.Add(topRow);

                var weightRow = SpsTugUIBind.CreateLabeledSlider(
                    "最大权重", "达到满值距离时该形态键的权重",
                    0f, 100f, v => $"{v:F0}%",
                    out var slW, out var lbW);
                slW.SetValueWithoutNotify(entry.targetWeight);
                lbW.text = $"{entry.targetWeight:F0}%";
                slW.RegisterValueChangedCallback(evt =>
                {
                    lbW.text = $"{evt.newValue:F0}%";
                    if (!_suppressCallbacks) SetExtraBlendShapeWeight(index, evt.newValue);
                });
                item.Add(weightRow);

                var togglesRow = new VisualElement();
                togglesRow.AddToClassList("sps-row-spread");
                togglesRow.style.marginBottom = 6;

                var scaleToggle = new Toggle("随距离渐变")
                {
                    value = entry.scaleWithPull,
                    tooltip = "开启：在「开始 → 满值」拉出距离之间平滑过渡；关闭：进入拉扯即保持最大权重"
                };
                scaleToggle.RegisterValueChangedCallback(evt =>
                {
                    if (!_suppressCallbacks) SetExtraBlendShapeScaleWithPull(index, evt.newValue);
                });

                var holdToggle = new Toggle("弹回时保持") { value = entry.holdDuringSnapBack };
                holdToggle.RegisterValueChangedCallback(evt =>
                {
                    if (!_suppressCallbacks) SetExtraBlendShapeHold(index, evt.newValue);
                });

                togglesRow.Add(scaleToggle);
                togglesRow.Add(holdToggle);
                item.Add(togglesRow);

                if (entry.scaleWithPull)
                {
                    var geo = comp.geometry ?? new SpsTugGeometrySettings();
                    var totalSpanMm = Mathf.Max(20f, Mathf.Max(0.02f, geo.maxPullDistance - geo.pullStartDepth) * 1000f);
                    var trigMm = Mathf.Max(0f, entry.triggerPullDistance * 1000f);
                    var fullMm = Mathf.Max(trigMm, entry.fullPullDistance * 1000f);
                    var sliderHighLimit = Mathf.Max(totalSpanMm, fullMm, 60f);

                    var rangeBox = new VisualElement();
                    rangeBox.style.marginBottom = 6;

                    var rangeHeader = new VisualElement();
                    rangeHeader.AddToClassList("sps-slider-header");
                    var rangeTitle = new Label("生效拉出距离");
                    rangeTitle.AddToClassList("sps-slider-label");
                    var rangeReadout = new Label($"{trigMm:F1} ~ {fullMm:F1} mm");
                    rangeReadout.AddToClassList("sps-slider-value");
                    rangeHeader.Add(rangeTitle);
                    rangeHeader.Add(rangeReadout);
                    rangeBox.Add(rangeHeader);

                    var mmSlider = new MinMaxSlider(trigMm, fullMm, 0f, sliderHighLimit);
                    mmSlider.tooltip = "左端：开始触发的拉出距离（mm）；右端：达到最大权重的拉出距离（mm）";
                    mmSlider.AddToClassList("sps-slider-control");
                    rangeBox.Add(mmSlider);

                    var numRow = new VisualElement();
                    numRow.AddToClassList("sps-row-spread");
                    numRow.style.marginTop = 3;

                    var trigField = new FloatField("开始(mm)") { value = (float)Math.Round(trigMm, 1) };
                    trigField.style.width = 114;
                    var fullField = new FloatField("满值(mm)") { value = (float)Math.Round(fullMm, 1) };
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

                    numRow.Add(trigField);
                    numRow.Add(fullField);
                    rangeBox.Add(numRow);
                    item.Add(rangeBox);
                }

                var bottomRow = new VisualElement();
                bottomRow.AddToClassList("sps-row-spread");
                var smrLbl = new Label("目标网格");
                smrLbl.AddToClassList("sps-slot-meta");

                var smrField = new ObjectField { objectType = typeof(SkinnedMeshRenderer), allowSceneObjects = true, value = entry.renderer };
                smrField.tooltip = "留空则默认使用主皮肤网格";
                smrField.style.width = 155;
                smrField.RegisterValueChangedCallback(evt =>
                {
                    if (!_suppressCallbacks) SetExtraBlendShapeRenderer(index, evt.newValue as SkinnedMeshRenderer);
                });

                bottomRow.Add(smrLbl);
                bottomRow.Add(smrField);
                item.Add(bottomRow);

                _extraListContainer.Add(item);
            }
        }

        private void UpdateDiagrams()
        {
            var comp = FirstComponent;
            if (comp == null) return;

            var geo = comp.geometry ?? new SpsTugGeometrySettings();
            var dyn = comp.dynamics ?? new SpsTugDynamicsSettings();
            var bs = comp.blendShapes;
            var wrapOn = bs != null && bs.enablePreTugBlendShape && !string.IsNullOrEmpty(bs.preTugBlendShapeName);

            _lifecycleDiagram?.UpdateValues(
                geo.latchEnterDepth,
                geo.pullStartDepth,
                geo.maxPullDistance,
                wrapOn,
                bs != null ? bs.preTugLeadDepth : -0.02f,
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
                _previewStatusLabel.text = "Play Mode 运行中，编辑期预览已自动暂停。";
                return;
            }

            if (_preview == null)
            {
                _previewStatusLabel.text = "预览未初始化。";
                return;
            }

            if (!string.IsNullOrEmpty(_preview.StatusMessage))
            {
                _previewStatusLabel.text = "预览状态：" + _preview.StatusMessage;
                return;
            }

            if (_showSubdivided && !string.IsNullOrEmpty(_preview.SubdivPreviewSummary))
            {
                _previewStatusLabel.text = _preview.SubdivPreviewSummary;
                return;
            }

            _previewStatusLabel.text = _preview.AffectedVertexCount > 0
                ? $"实时就绪：材质槽 [{_preview.ActiveSubmeshIndex}] · 遮罩影响 {_preview.AffectedVertexCount:N0} 个顶点（拖动滑杆实时形变）"
                : "在 Scene 视图中可查看 Socket 位置与实时形变线框。";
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
            var pullStart = comp != null && comp.geometry != null ? comp.geometry.pullStartDepth : -0.015f;
            var dispMm = Mathf.Max(0f, Mathf.Lerp(pullStart, maxPull, Mathf.Clamp01(t)) - pullStart) * 1000f;
            return $"{t * 100f:F0}%（约 +{dispMm:F1} mm）";
        }

        private static void UpdateBlendShapePickerButton(Button btn, SkinnedMeshRenderer renderer, string shapeName)
        {
            if (btn == null) return;
            btn.RemoveFromClassList("sps-picker-btn--missing");

            if (string.IsNullOrEmpty(shapeName))
            {
                btn.text = "点击选择形态键... ▾";
                return;
            }

            var mesh = renderer != null ? renderer.sharedMesh : null;
            var exists = mesh == null || mesh.GetBlendShapeIndex(shapeName) >= 0;
            if (!exists)
            {
                btn.AddToClassList("sps-picker-btn--missing");
                btn.text = $"⚠ {shapeName}（当前网格不存在） ▾";
            }
            else
            {
                btn.text = $"{shapeName}  ▾";
            }
        }

        // ==================================================================
        // 序列化写回与按钮操作（全部支持 Undo + 多选）
        // ==================================================================

        private void ApplyFloatToAll(string path, float value)
        {
            var prop = serializedObject.FindProperty(path);
            if (prop == null) return;
            prop.floatValue = value;
            serializedObject.ApplyModifiedProperties();
            if (_preview != null) _preview.Invalidate();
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
            Undo.RecordObject(comp, "添加联动形态键");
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
            Undo.RecordObject(comp, "移除联动形态键");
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
            Undo.RecordObject(comp, "选择联动形态键");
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
            Undo.RecordObject(comp, "调整联动形态键权重");
            comp.blendShapes.extraBlendShapes[index].targetWeight = weight;
            EditorUtility.SetDirty(comp);
            if (_preview != null) _preview.Invalidate();
            SceneView.RepaintAll();
        }

        private void SetExtraBlendShapeScaleWithPull(int index, bool scaleWithPull)
        {
            var comp = FirstComponent;
            if (comp?.blendShapes?.extraBlendShapes == null || index >= comp.blendShapes.extraBlendShapes.Count) return;
            Undo.RecordObject(comp, "切换按拉出距离渐变");
            comp.blendShapes.extraBlendShapes[index].scaleWithPull = scaleWithPull;
            EditorUtility.SetDirty(comp);
            serializedObject.Update();
            if (_preview != null) _preview.Invalidate();
            RefreshAllFromComponent();
            SceneView.RepaintAll();
        }

        private void SetExtraBlendShapePullRange(int index, float triggerMeters, float fullMeters)
        {
            var comp = FirstComponent;
            if (comp?.blendShapes?.extraBlendShapes == null || index >= comp.blendShapes.extraBlendShapes.Count) return;
            Undo.RecordObject(comp, "调整联动形态键触发区间");
            var entry = comp.blendShapes.extraBlendShapes[index];
            entry.triggerPullDistance = Mathf.Max(0f, triggerMeters);
            entry.fullPullDistance = Mathf.Max(entry.triggerPullDistance, fullMeters);
            EditorUtility.SetDirty(comp);
            if (_preview != null) _preview.Invalidate();
            SceneView.RepaintAll();
        }

        private void SetExtraBlendShapeHold(int index, bool hold)
        {
            var comp = FirstComponent;
            if (comp?.blendShapes?.extraBlendShapes == null || index >= comp.blendShapes.extraBlendShapes.Count) return;
            Undo.RecordObject(comp, "切换回弹保持");
            comp.blendShapes.extraBlendShapes[index].holdDuringSnapBack = hold;
            EditorUtility.SetDirty(comp);
        }

        private void SetExtraBlendShapeRenderer(int index, SkinnedMeshRenderer smr)
        {
            var comp = FirstComponent;
            if (comp?.blendShapes?.extraBlendShapes == null || index >= comp.blendShapes.extraBlendShapes.Count) return;
            Undo.RecordObject(comp, "修改联动形态键渲染器");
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
                EditorUtility.DisplayDialog(SpsTugUiUtil.DisplayName, "枚举 SPS Socket 时出错：" + e.Message, "好");
                return;
            }

            if (sockets == null || sockets.Count == 0)
            {
                EditorUtility.DisplayDialog(
                    SpsTugUiUtil.DisplayName,
                    "未在当前 Avatar 中找到 VRCFury SPS Socket。\n请先用 VRCFury 添加一个 SPS Socket，再重新选择。",
                    "好");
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
            menu.AddItem(new GUIContent("清除 Socket 引用"), component.targetSpsSocket == null,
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
                Undo.RecordObject(comp, "自动定位 Body");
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
                EditorUtility.DisplayDialog(SpsTugUiUtil.DisplayName, "未能在当前 Avatar 下找到蒙皮网格，请手动拖入 Target Mesh。", "好");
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
                EditorUtility.DisplayDialog(SpsTugUiUtil.DisplayName, message, "好");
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
            EditorUtility.DisplayDialog(SpsTugUiUtil.DisplayName, msg, ok ? "好" : "知道了");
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
            if (!ok) EditorUtility.DisplayDialog(SpsTugUiUtil.DisplayName, msg, "好");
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
                EditorUtility.DisplayDialog(SpsTugUiUtil.DisplayName, "尚未指定有效的 SPS Socket。", "好");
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
            var famLabel = string.IsNullOrEmpty(family) ? "未知/第三方" : family;

            switch (comp.backendMode)
            {
                case SpsTugBackendMode.BuildTimeSubdivBlendShape:
                    hint = $"当前：形态键变形 · 零材质改动，兼容 {famLabel}。";
                    return SpsTugBackendMode.BuildTimeSubdivBlendShape;

                case SpsTugBackendMode.GpuShaderTessellation:
                    if (family == "lilToon")
                        hint = LilToonTessShaderGenerator.IsAvailable
                            ? "✓ 已识别 lilToon：将自动生成同源 GPU 曲面细分着色器，光照与描边完全一致。"
                            : "⚠ lilToon 缺少细分变体，建议改用「形态键变形」。";
                    else if (family == "Poiyomi")
                        hint = PoiyomiTessShaderGenerator.IsTemplateReady
                            ? "✓ 已识别 Poiyomi：将自动生成同源 GPU 曲面细分着色器（兼容锁定/解锁材质）。"
                            : "⚠ 缺少 Poiyomi 细分模板，建议改用「形态键变形」。";
                    else if (family == "Unity 内置")
                        hint = "✓ 已识别 Unity 内置材质：将使用独立 GPU 曲面细分着色器。";
                    else
                        hint = "⚠ 第三方着色器强开 GPU 细分外观为近似还原；如有色差请切回「形态键变形」。";
                    return SpsTugBackendMode.GpuShaderTessellation;

                case SpsTugBackendMode.ProceduralBonePhysBone:
                    hint = "当前：动骨物理回弹 · 生成程序化骨骼与 PhysBone，不改动材质。";
                    return SpsTugBackendMode.ProceduralBonePhysBone;

                case SpsTugBackendMode.AutoAggressive:
                    if (family == "lilToon" && LilToonTessShaderGenerator.IsAvailable)
                    {
                        hint = "✓ 自动优先 GPU：已识别 lilToon，将启用同源 GPU 细分（失败自动回退形态键）。";
                        return SpsTugBackendMode.GpuShaderTessellation;
                    }
                    if (family == "Poiyomi" && PoiyomiTessShaderGenerator.IsTemplateReady)
                    {
                        hint = "✓ 自动优先 GPU：已识别 Poiyomi，将启用同源 GPU 细分（失败自动回退形态键）。";
                        return SpsTugBackendMode.GpuShaderTessellation;
                    }
                    if (family == "Unity 内置")
                    {
                        hint = "✓ 自动优先 GPU：已识别内置材质，将启用 GPU 曲面细分。";
                        return SpsTugBackendMode.GpuShaderTessellation;
                    }
                    hint = $"当前材质为 {famLabel}，将安全回退至「形态键变形」。";
                    return SpsTugBackendMode.BuildTimeSubdivBlendShape;

                default: // Auto
                    if (family == "Unity 内置")
                    {
                        hint = "自动选择：已识别内置材质，将启用「GPU 实时细分」。";
                        return SpsTugBackendMode.GpuShaderTessellation;
                    }
                    hint = string.IsNullOrEmpty(family)
                        ? "自动选择：将采用零材质风险的「形态键变形」。"
                        : $"自动选择：已识别 {family}，默认走零材质改动的「形态键变形」（可勾选上方优先 GPU）。";
                    return SpsTugBackendMode.BuildTimeSubdivBlendShape;
            }
        }

        private static string DescribeActiveEngineSummary(SpsSocketTugComponent comp)
        {
            var effective = ResolveEffectiveBackend(comp, out _);
            var family = DetectShaderFamily(comp.targetMesh);
            var famText = string.IsNullOrEmpty(family) ? string.Empty : $" · {family}";

            switch (effective)
            {
                case SpsTugBackendMode.GpuShaderTessellation:
                    return $"引擎：GPU 实时细分{famText}";
                case SpsTugBackendMode.ProceduralBonePhysBone:
                    return $"引擎：动骨物理回弹{famText}";
                default:
                    return $"引擎：形态键变形{famText}";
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
                if (SpsTugShaderLibrary.IsUnityBuiltin(mat.shader)) return "Unity 内置";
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
