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
using Vrc.SpsSocketTug.Editor.VrcFuryInterop;


namespace Vrc.SpsSocketTug.Editor.UI
{
    public sealed partial class SpsSocketTugEditor
    {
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

            var targetRow = new VisualElement();
            targetRow.AddToClassList("sps-row");
            targetRow.style.marginBottom = 2;

            _ofMenuInstallTarget = new ObjectField(T("MA 目标菜单", "MA インストール先", "MA Target Menu", "MA 대상 메뉴"))
            {
                objectType = typeof(UnityEngine.Object),
                allowSceneObjects = true,
                tooltip = T(
                    "可选：拖入场景中带 MA Menu Item 的物体（安装到该位置并忽略其原有设置），或拖入 VRCExpressionsMenu 资产；留空自动安装",
                    "任意：シーン内の MA Menu Item 付きオブジェクト（元の設定を無視して同位置に配置）または VRCExpressionsMenu 資産（空欄なら自動配置）",
                    "Optional: scene GameObject with MA Menu Item (installed at its slot, ignoring its settings) or a VRCExpressionsMenu asset; blank auto-installs",
                    "선택: 씬의 MA Menu Item 오브젝트(기존 설정 무시 후 해당 위치에 설치) 또는 VRCExpressionsMenu 에셋 (비워두면 자동 설치)")
            };
            _ofMenuInstallTarget.style.flexGrow = 1;
            _ofMenuInstallTarget.RegisterValueChangedCallback(evt =>
            {
                if (_suppressCallbacks) return;

                var raw = evt.newValue;
                if (raw == null || raw is VRCExpressionsMenu)
                {
                    ApplyObjectRefToAll("blendShapes.menuInstallTarget", raw);
                    return;
                }

                if (ModularAvatarMenuAdapter.TryResolveTargetMenuItemObject(raw, out var menuItemGo))
                {
                    if (_ofMenuInstallTarget.value != menuItemGo)
                    {
                        _ofMenuInstallTarget.SetValueWithoutNotify(menuItemGo);
                    }
                    ApplyObjectRefToAll("blendShapes.menuInstallTarget", menuItemGo);
                    return;
                }

                // 拖入的物体不带 MA Menu Item 且不是 VRCExpressionsMenu 资产时回滚并提示
                _ofMenuInstallTarget.SetValueWithoutNotify(evt.previousValue);
                EditorUtility.DisplayDialog(
                    SpsTugUiUtil.DisplayName,
                    T(
                        "请选择场景中带有 MA Menu Item 组件的物体，或 VRCExpressionsMenu 资产。",
                        "MA Menu Item コンポーネントを持つシーンオブジェクト、または VRCExpressionsMenu 資産を選択してください。",
                        "Please select a scene GameObject with a Modular Avatar Menu Item component, or a VRCExpressionsMenu asset.",
                        "MA Menu Item 컴포넌트가 있는 씬 오브젝트 또는 VRCExpressionsMenu 에셋을 선택해 주세요."),
                    "OK");
            });

            var pickMenuItemBtn = new Button(ShowMaMenuItemPicker)
            {
                text = T("选择...", "選択...", "Pick...", "선택..."),
                tooltip = T(
                    "从当前 Avatar 场景层级中快速选择带有 MA Menu Item 的物体",
                    "Avatar 階層内の MA Menu Item 付きオブジェクトから選択",
                    "Pick a scene GameObject with MA Menu Item under this avatar",
                    "현재 아바타 계층의 MA Menu Item 오브젝트에서 선택")
            };
            pickMenuItemBtn.AddToClassList("sps-btn");

            targetRow.Add(_ofMenuInstallTarget);
            targetRow.Add(pickMenuItemBtn);
            sysCard.Add(targetRow);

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

        private void ShowMaMenuItemPicker()
        {
            var component = target as SpsSocketTugComponent;
            if (component == null) return;

            var avatarRoot = SpsTugUiUtil.FindAvatarRoot(component.gameObject);
            var menu = new GenericMenu();
            var currentTarget = component.blendShapes != null ? component.blendShapes.menuInstallTarget : null;

            if (!ModularAvatarMenuAdapter.IsAvailable)
            {
                menu.AddDisabledItem(new GUIContent(T(
                    "当前工程未安装 Modular Avatar",
                    "Modular Avatar が見つかりません",
                    "Modular Avatar is not installed",
                    "Modular Avatar가 설치되어 있지 않습니다")));
            }
            else
            {
                var items = ModularAvatarMenuAdapter.FindAllMenuItemObjects(avatarRoot);
                if (items.Count == 0)
                {
                    menu.AddDisabledItem(new GUIContent(T(
                        "当前 Avatar 下未找到 MA Menu Item 物体",
                        "Avatar 内に MA Menu Item が見つかりません",
                        "No MA Menu Item objects found under this avatar",
                        "현재 아바타에서 MA Menu Item 오브젝트를 찾지 못했습니다")));
                }
                else
                {
                    for (var i = 0; i < items.Count; i++)
                    {
                        var go = items[i];
                        if (go == null) continue;
                        var path = avatarRoot != null
                            ? AnimationUtility.CalculateTransformPath(go.transform, avatarRoot.transform)
                            : go.name;
                        if (string.IsNullOrEmpty(path)) path = go.name;
                        var displayPath = path.Replace("/", " ▸ ");
                        var isSelected = currentTarget == go;
                        var captured = go;
                        menu.AddItem(new GUIContent(displayPath), isSelected,
                            () => ApplyObjectRefToAll("blendShapes.menuInstallTarget", captured));
                    }
                }
            }

            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent(T(
                "清除目标菜单（自动安装）",
                "インストール先をクリア（自動配置）",
                "Clear Target Menu (Auto Install)",
                "대상 메뉴 지우기 (자동 설치)")),
                currentTarget == null,
                () => ApplyObjectRefToAll("blendShapes.menuInstallTarget", null));
            menu.ShowAsContext();
        }
    }
}
