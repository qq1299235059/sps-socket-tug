using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
#if SPS_TUG_HAS_VRCFURY
using com.vrcfury.api;
using com.vrcfury.api.Components;
#endif
using Vrc.SpsSocketTug.Editor.Core;
using Vrc.SpsSocketTug.Editor.UI;

namespace Vrc.SpsSocketTug.Editor.VrcFuryInterop
{
    /// <summary>
    /// VRCFury 桥接器：在 NDMF Generating 阶段创建 Full Controller，
    /// 把目标 SPS Socket 的实时测量值注入到我们生成的 FX 控制器参数中。
    /// </summary>
    internal static class VrcFuryBridge
    {
        // VRCFury 内部测量参数魔法名（见 VRCFuryHapticPlugEditor 常量）
        private const string SpsDepthLocal = "__sps_depth_local";
        private const string SpsPlugRadiusLocal = "__sps_plug_radius_local";
        private const string SpsVelocityLocal = "__sps_velocity_local";

        private const string MenuIconsAssetDir = "Packages/com.vrc.sps-socket-tug/Editor/Resources/MenuIcons/";
        private const string IconMenu = "SpsTug_Icon_Menu";
        private const string IconToggle = "SpsTug_Icon_Toggle";
        private const string IconRadius = "SpsTug_Icon_Radius";
        private const string IconManualPull = "SpsTug_Icon_ManualPull";
        private const string IconReset = "SpsTug_Icon_Reset";

        private static Texture2D LoadMenuIcon(string iconName)
        {
            if (string.IsNullOrEmpty(iconName)) return null;
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(MenuIconsAssetDir + iconName + ".png");
            if (tex != null) return tex;
            return Resources.Load<Texture2D>("MenuIcons/" + iconName);
        }

        /// <summary>
        /// 在组件节点下创建桥接物体，并写入 Full Controller + Inject Parameters。
        /// </summary>
        public static GameObject CreateBridge(SpsTugInstance inst, Transform parent)
        {
#if !SPS_TUG_HAS_VRCFURY
            Debug.LogError(
                "[SPS Socket Tug] 未检测到 VRCFury（com.vrcfury.vrcfury）。无法建立 SPS 深度/速度参数注入与控制器合并，" +
                "请先通过 VRChat Creator Companion (VCC) 安装 VRCFury。");
            return null;
#else
            var bridgeGo = new GameObject(SpsTugConstants.BridgeNamePrefix + inst.Id);
            bridgeGo.transform.SetParent(parent, false);

            var fullController = FuryComponents.CreateFullController(bridgeGo);
            fullController.AddController(inst.Controller.Controller, VRCAvatarDescriptor.AnimLayerType.FX);
            // 注意：不要把 Tug_SPS_* 标记为 global param。
            // VRCFury 会按 FullController 所在物体为每个实例做唯一化重命名，
            // 这样同一个 Avatar 上挂多个 Socket Tug 时参数不会互相覆盖。

            // VRCFury 的测量注入只认 socket.owner() —— 而 owner() 的定义就是「Socket 组件自己所在的那个物体」
            // （见 VRCFury 源码 VFGameObjectExtensions.owner：VRCFuryComponent 返回 component.gameObject）。
            // 因此这里绝不能沿父链往上找 VRCFury 组件：Avatar 根上往往已经有一个 VRCFury（例如 FixWriteDefaults），
            // 沿父链会错误地把注入源指向根节点，导致
            //   Cannot inject parameter '__sps_depth_local' ... the source does not support this parameter
            // 从而**中断整个 Avatar 构建**。
            var sourceObject = inst.Socket != null && inst.Socket.Owner != null
                ? inst.Socket.Owner
                : inst.Component != null ? inst.Component.gameObject : null;
            var sourceIsSocketOwner = sourceObject != null && VrcFuryReflectionAdapter.HasSocketOn(sourceObject);

            if (sourceObject != null && sourceIsSocketOwner)
            {
                fullController.AddInjectedParam(sourceObject, SpsDepthLocal, SpsTugConstants.ParamDepth);
                fullController.AddInjectedParam(sourceObject, SpsPlugRadiusLocal, SpsTugConstants.ParamPlugRadius);
                fullController.AddInjectedParam(sourceObject, SpsVelocityLocal, SpsTugConstants.ParamVelocity);
            }
            else
            {
                // 解析到的「VRCFury 主物体」上没有 SPS Socket 组件时，VRCFury 的 ParameterInjectService
                // 会以 “the source does not support this parameter” 直接**中断整个 Avatar 构建**。
                // 与其让构建失败，不如跳过注入并明确报错：这样至少形态键/骨骼变形仍然可用，
                // 用户也能从这条日志知道「深度/速度没有接上」。
                Debug.LogError(
                    $"[SPS Socket Tug] 无法为「{(sourceObject != null ? sourceObject.name : "null")}」建立参数注入：" +
                    "该物体上找不到 VRCFury SPS Socket 组件。已跳过 Inject Parameters —— 变形仍会生成，" +
                    "但不会有拔出时的深度/速度驱动。请确认 targetSpsSocket 指向的物体本身挂着 SPS Socket。");
            }

            // 游戏内菜单：总开关 + Plug 粗细适配轮盘 + 手动摆拍轮盘（无缝优先走 Modular Avatar，未装 MA 自动回退 VRCFury）
            if (inst.BlendShapeSettings != null)
            {
                TryAddInGameMenus(bridgeGo, inst.AvatarRoot, fullController, inst.BlendShapeSettings);
            }

            // 速度平滑：VRCFury 的 FullController.smoothedPrms 会生成一个平滑副本，
            // 并把本控制器内对该参数的**读取**改写成平滑值（includeWrites=false），
            // 正好就是 velocitySmoothing 与内部抽拔强粘连想要的效果，无需在 Animator 里做 EMA 算术。
            if (inst.Dynamics.enableVelocityFriction || inst.Dynamics.enableInternalDrag)
            {
                VrcFuryReflectionAdapter.TryAddVelocitySmoothing(
                    bridgeGo, SpsTugConstants.ParamVelocity, inst.Dynamics.velocitySmoothing);
            }

            return bridgeGo;
#endif
        }

        /// <summary>
        /// 构建游戏内菜单控件与参数清单（按当前 <see cref="SpsTugL10n.Current"/> 本地化标签，并供单元测试直接校验）。
        /// </summary>
        internal static bool BuildInGameMenuSpec(
            SpsTugBlendShapeSettings bs,
            out List<VRCExpressionParameters.Parameter> paramList,
            out List<VRCExpressionsMenu.Control> controlList,
            out List<string> globalParams,
            out string resolvedFolderName)
        {
            paramList = new List<VRCExpressionParameters.Parameter>();
            controlList = new List<VRCExpressionsMenu.Control>();
            globalParams = new List<string>();
            resolvedFolderName = string.Empty;

            if (bs == null) return false;

            var hasToggle = bs.enableSystemToggle && !string.IsNullOrWhiteSpace(bs.systemToggleParameter);
            var hasWheel = bs.enableWrapWheel && !string.IsNullOrWhiteSpace(bs.wrapWheelParameter) && !string.IsNullOrEmpty(bs.preTugBlendShapeName);
            var hasManualWheel = bs.enableManualPullWheel && !string.IsNullOrWhiteSpace(bs.manualPullWheelParameter);
            if (!hasToggle && !hasWheel && !hasManualWheel) return false;

            if (hasToggle)
            {
                var toggleParam = bs.systemToggleParameter.Trim();
                globalParams.Add(toggleParam);
                paramList.Add(new VRCExpressionParameters.Parameter
                {
                    name = toggleParam,
                    valueType = VRCExpressionParameters.ValueType.Bool,
                    defaultValue = bs.systemToggleDefaultOn ? 1f : 0f,
                    saved = true,
                    networkSynced = true
                });

                controlList.Add(new VRCExpressionsMenu.Control
                {
                    name = SpsTugL10n.MenuLabelToggle(hasWheel || hasManualWheel),
                    icon = LoadMenuIcon(IconToggle),
                    type = VRCExpressionsMenu.Control.ControlType.Toggle,
                    parameter = new VRCExpressionsMenu.Control.Parameter { name = toggleParam },
                    value = 1f
                });
            }

            if (hasWheel)
            {
                var wheelParam = bs.wrapWheelParameter.Trim();
                globalParams.Add(wheelParam);
                paramList.Add(new VRCExpressionParameters.Parameter
                {
                    name = wheelParam,
                    valueType = VRCExpressionParameters.ValueType.Float,
                    defaultValue = Mathf.Clamp01(bs.wrapWheelDefaultValue),
                    saved = true,
                    networkSynced = true
                });

                controlList.Add(new VRCExpressionsMenu.Control
                {
                    name = SpsTugL10n.MenuLabelRadius(),
                    icon = LoadMenuIcon(IconRadius),
                    type = VRCExpressionsMenu.Control.ControlType.RadialPuppet,
                    parameter = new VRCExpressionsMenu.Control.Parameter { name = string.Empty },
                    value = 1f,
                    subParameters = new[]
                    {
                        new VRCExpressionsMenu.Control.Parameter { name = wheelParam }
                    }
                });
            }

            if (hasManualWheel)
            {
                var manualParam = bs.manualPullWheelParameter.Trim();
                var resetParam = bs.GetManualPullResetParameter();

                globalParams.Add(manualParam);
                globalParams.Add(resetParam);

                paramList.Add(new VRCExpressionParameters.Parameter
                {
                    name = manualParam,
                    valueType = VRCExpressionParameters.ValueType.Float,
                    defaultValue = 0f,
                    saved = false,
                    networkSynced = true
                });

                // 复位按钮使用 Local-Only Bool（占 0 bit 同步内存），按下瞬间经 VRCAvatarParameterDriver 把 manualParam 归零并同步
                paramList.Add(new VRCExpressionParameters.Parameter
                {
                    name = resetParam,
                    valueType = VRCExpressionParameters.ValueType.Bool,
                    defaultValue = 0f,
                    saved = false,
                    networkSynced = false
                });

                controlList.Add(new VRCExpressionsMenu.Control
                {
                    name = SpsTugL10n.MenuLabelManualPull(),
                    icon = LoadMenuIcon(IconManualPull),
                    type = VRCExpressionsMenu.Control.ControlType.RadialPuppet,
                    parameter = new VRCExpressionsMenu.Control.Parameter { name = string.Empty },
                    value = 1f,
                    subParameters = new[]
                    {
                        new VRCExpressionsMenu.Control.Parameter { name = manualParam }
                    }
                });

                controlList.Add(new VRCExpressionsMenu.Control
                {
                    name = SpsTugL10n.MenuLabelReset(),
                    icon = LoadMenuIcon(IconReset),
                    type = VRCExpressionsMenu.Control.ControlType.Button,
                    parameter = new VRCExpressionsMenu.Control.Parameter { name = resetParam },
                    value = 1f
                });
            }

            resolvedFolderName = SpsTugL10n.ResolveMenuFolderName(bs.menuFolderName);
            return true;
        }

#if SPS_TUG_HAS_VRCFURY
        /// <summary>
        /// 生成游戏内控制菜单：总开关（Bool 1 bit）、半径调节轮盘（Float 8 bits）与手动摆拍轮盘/复位按钮。
        /// 1. 将参数注册为 Global Param + VRCExpressionParameters，保证无论由 MA 还是 VRCFury 安装菜单都能与 FX 控制器 100% 匹配；
        /// 2. 检测到 Modular Avatar 时：
        ///    · 若未指定目标菜单且父级已有 MA Menu Group / MA Menu Item，则直接挂载 MA Menu Item 无缝并入父级 MA 菜单；
        ///    · 否则挂载 MA Menu Installer（支持指定 Install Target 子菜单，默认安装到 Avatar 根菜单并由 MA 自动分页）；
        /// 3. 未安装 Modular Avatar 时自动回退到 VRCFury FullController.AddMenu。
        /// </summary>
        private static void TryAddInGameMenus(
            GameObject bridgeGo,
            GameObject avatarRoot,
            FuryFullController fullController,
            SpsTugBlendShapeSettings bs)
        {
            if (!BuildInGameMenuSpec(bs, out var paramList, out var controlList, out var globalParams, out var folderName))
            {
                return;
            }

            try
            {
                foreach (var gp in globalParams)
                {
                    fullController.AddGlobalParam(gp);
                }

                var folderIcon = LoadMenuIcon(IconMenu);
                var wrapInFolder = controlList.Count > 1 && !string.IsNullOrEmpty(folderName);

                var rootMenu = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
                rootMenu.name = "SPS Tug Menu";
                VRCExpressionsMenu subMenu = null;

                if (wrapInFolder)
                {
                    subMenu = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
                    subMenu.name = "SPS Tug SubMenu";
                    subMenu.controls = controlList;
                    rootMenu.controls = new List<VRCExpressionsMenu.Control>
                    {
                        new VRCExpressionsMenu.Control
                        {
                            name = folderName,
                            icon = folderIcon,
                            type = VRCExpressionsMenu.Control.ControlType.SubMenu,
                            subMenu = subMenu
                        }
                    };
                }
                else
                {
                    rootMenu.controls = controlList;
                }

                var installedByMa = ModularAvatarMenuAdapter.TryInstallMenu(
                    bridgeGo, avatarRoot, rootMenu, subMenu, folderIcon, controlList, paramList, folderName, bs.menuInstallTarget);
                if (!installedByMa)
                {
                    var prms = ScriptableObject.CreateInstance<VRCExpressionParameters>();
                    prms.parameters = paramList.ToArray();
                    fullController.AddParams(prms);
                    fullController.AddMenu(rootMenu);
                }

                var hasToggle = bs.enableSystemToggle && !string.IsNullOrEmpty(bs.systemToggleParameter);
                var hasWheel = bs.enableWrapWheel && !string.IsNullOrEmpty(bs.wrapWheelParameter) && !string.IsNullOrEmpty(bs.preTugBlendShapeName);
                var hasManualWheel = bs.enableManualPullWheel && !string.IsNullOrEmpty(bs.manualPullWheelParameter);
                Debug.Log("[SPS Socket Tug] 已生成游戏内菜单（" + (installedByMa ? "Modular Avatar" : "VRCFury") + "）：" +
                          (hasToggle ? $"总开关({bs.systemToggleParameter}) " : "") +
                          (hasWheel ? $"半径轮盘({bs.wrapWheelParameter}) " : "") +
                          (hasManualWheel ? $"手动摆拍轮盘({bs.manualPullWheelParameter}) + 复位({bs.GetManualPullResetParameter()})" : ""));
            }
            catch (Exception e)
            {
                Debug.LogWarning("[SPS Socket Tug] 生成游戏内菜单失败（不影响变形）：" + e.Message);
            }
        }
#endif
    }
}
