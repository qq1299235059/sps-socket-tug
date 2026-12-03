using System;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using com.vrcfury.api;
using com.vrcfury.api.Components;
using Vrc.SpsSocketTug.Editor.Core;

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
            var sourceIsSocketOwner = sourceObject != null && HasSocketOn(sourceObject);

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

            // 游戏内菜单：总开关 + Plug 粗细适配轮盘（无缝优先走 Modular Avatar 菜单系统，未装 MA 自动回退 VRCFury）
            if (inst.BlendShapeSettings != null)
            {
                TryAddInGameMenus(bridgeGo, fullController, inst.BlendShapeSettings);
            }

            // 速度平滑：VRCFury 的 FullController.smoothedPrms 会生成一个平滑副本，
            // 并把本控制器内对该参数的**读取**改写成平滑值（includeWrites=false），
            // 正好就是 velocitySmoothing 与内部抽拔强粘连想要的效果，无需在 Animator 里做 EMA 算术。
            if (inst.Dynamics.enableVelocityFriction || inst.Dynamics.enableInternalDrag)
            {
                TryAddVelocitySmoothing(bridgeGo, SpsTugConstants.ParamVelocity, inst.Dynamics.velocitySmoothing);
            }

            return bridgeGo;
        }

        /// <summary>
        /// 通过反射给 VRCFury 的 FullController 追加一条参数平滑配置。
        /// VRCFury 的 FullController / SmoothParamEntry 都是 internal 类型，因此只能用反射；
        /// 失败时只打警告（不影响主体功能，速度只是不做平滑）。
        /// </summary>
        private static void TryAddVelocitySmoothing(GameObject bridgeGo, string paramName, float smoothingSeconds)
        {
            try
            {
                var component = bridgeGo.GetComponents<MonoBehaviour>()
                    .FirstOrDefault(c => c != null && c.GetType().FullName == "VF.Model.VRCFury");
                if (component == null)
                {
                    Debug.LogWarning("[SPS Socket Tug] 找不到 VRCFury 组件，跳过速度平滑配置。");
                    return;
                }

                var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                var content = component.GetType().GetField("content", flags)?.GetValue(component);
                if (content == null)
                {
                    Debug.LogWarning("[SPS Socket Tug] VRCFury FullController 内容为空，跳过速度平滑配置。");
                    return;
                }

                var list = content.GetType().GetField("smoothedPrms", flags)?.GetValue(content) as System.Collections.IList;
                if (list == null)
                {
                    Debug.LogWarning("[SPS Socket Tug] 当前 VRCFury 版本不支持 smoothedPrms，跳过速度平滑配置。");
                    return;
                }

                var elementType = list.GetType().IsGenericType
                    ? list.GetType().GetGenericArguments()[0]
                    : list.GetType().GetElementType();
                if (elementType == null)
                {
                    return;
                }

                var entry = Activator.CreateInstance(elementType, true);
                elementType.GetField("name", flags)?.SetValue(entry, paramName);
                elementType.GetField("smoothingDuration", flags)?.SetValue(entry, Mathf.Clamp(smoothingSeconds, 0.01f, 2f));

                var rangeField = elementType.GetField("range", flags);
                if (rangeField != null && rangeField.FieldType.IsEnum)
                {
                    // 速度是有符号量，用 -10000~10000 的范围最安全（ZeroToInfinity 会把负值截断）
                    var value = Enum.Parse(rangeField.FieldType, "Neg10kTo10k");
                    rangeField.SetValue(entry, value);
                }

                list.Add(entry);
                EditorUtility.SetDirty(component);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[SPS Socket Tug] 配置速度平滑失败（不影响变形，只是 velocity 不做平滑）：{e.Message}");
            }
        }

        /// <summary>
        /// VRCFury 的测量注入只接受 socket.owner()（挂 VRCFury 主组件的物体），
        /// 因此沿父链找到 VRCFury 组件所在节点。
        /// </summary>
        /// <summary>
        /// 生成游戏内控制菜单：总开关（Bool 1 bit）与 Plug 粗细适配轮盘（Float 8 bits）。
        /// 1. 将参数注册为 Global Param + VRCExpressionParameters，保证无论由 MA 还是 VRCFury 安装菜单都能与 FX 控制器 100% 匹配；
        /// 2. 检测到 Modular Avatar 时：
        ///    · 若未指定目标菜单且父级已有 MA Menu Group / MA Menu Item，则直接挂载 MA Menu Item 无缝并入父级 MA 菜单；
        ///    · 否则挂载 MA Menu Installer（支持指定 Install Target 子菜单，默认安装到 Avatar 根菜单并由 MA 自动分页）；
        /// 3. 未安装 Modular Avatar 时自动回退到 VRCFury FullController.AddMenu。
        /// </summary>
        private static void TryAddInGameMenus(
            GameObject bridgeGo,
            com.vrcfury.api.Components.FuryFullController fullController,
            Vrc.SpsSocketTug.SpsTugBlendShapeSettings bs)
        {
            var hasToggle = bs.enableSystemToggle && !string.IsNullOrEmpty(bs.systemToggleParameter);
            var hasWheel = bs.enableWrapWheel && !string.IsNullOrEmpty(bs.wrapWheelParameter) && !string.IsNullOrEmpty(bs.preTugBlendShapeName);
            var hasManualWheel = bs.enableManualPullWheel && !string.IsNullOrEmpty(bs.manualPullWheelParameter);
            if (!hasToggle && !hasWheel && !hasManualWheel) return;

            try
            {
                var paramList = new System.Collections.Generic.List<VRCExpressionParameters.Parameter>();
                var controlList = new System.Collections.Generic.List<VRCExpressionsMenu.Control>();

                if (hasToggle)
                {
                    fullController.AddGlobalParam(bs.systemToggleParameter);
                    paramList.Add(new VRCExpressionParameters.Parameter
                    {
                        name = bs.systemToggleParameter,
                        valueType = VRCExpressionParameters.ValueType.Bool,
                        defaultValue = bs.systemToggleDefaultOn ? 1f : 0f,
                        saved = true,
                        networkSynced = true
                    });

                    controlList.Add(new VRCExpressionsMenu.Control
                    {
                        name = (hasWheel || hasManualWheel) ? "牵引开关" : "SPS 牵引开关",
                        icon = LoadMenuIcon(IconToggle),
                        type = VRCExpressionsMenu.Control.ControlType.Toggle,
                        parameter = new VRCExpressionsMenu.Control.Parameter { name = bs.systemToggleParameter },
                        value = 1f
                    });
                }

                if (hasWheel)
                {
                    fullController.AddGlobalParam(bs.wrapWheelParameter);
                    paramList.Add(new VRCExpressionParameters.Parameter
                    {
                        name = bs.wrapWheelParameter,
                        valueType = VRCExpressionParameters.ValueType.Float,
                        defaultValue = Mathf.Clamp01(bs.wrapWheelDefaultValue),
                        saved = true,
                        networkSynced = true
                    });

                    controlList.Add(new VRCExpressionsMenu.Control
                    {
                        name = "半径调节",
                        icon = LoadMenuIcon(IconRadius),
                        type = VRCExpressionsMenu.Control.ControlType.RadialPuppet,
                        parameter = new VRCExpressionsMenu.Control.Parameter { name = string.Empty },
                        value = 1f,
                        subParameters = new[]
                        {
                            new VRCExpressionsMenu.Control.Parameter { name = bs.wrapWheelParameter }
                        }
                    });
                }

                if (hasManualWheel)
                {
                    var manualParam = bs.manualPullWheelParameter.Trim();
                    var resetParam = bs.GetManualPullResetParameter();

                    fullController.AddGlobalParam(manualParam);
                    fullController.AddGlobalParam(resetParam);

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
                        name = "手动牵引",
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
                        name = "牵引复位",
                        icon = LoadMenuIcon(IconReset),
                        type = VRCExpressionsMenu.Control.ControlType.Button,
                        parameter = new VRCExpressionsMenu.Control.Parameter { name = resetParam },
                        value = 1f
                    });
                }

                var folderName = string.IsNullOrWhiteSpace(bs.menuFolderName) ? string.Empty : bs.menuFolderName.Trim();
                var wrapInFolder = controlList.Count > 1 && !string.IsNullOrEmpty(folderName);

                var rootMenu = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
                rootMenu.name = "SPS Tug Menu";
                VRCExpressionsMenu subMenu = null;

                if (wrapInFolder)
                {
                    subMenu = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
                    subMenu.name = "SPS Tug SubMenu";
                    subMenu.controls = controlList;
                    rootMenu.controls = new System.Collections.Generic.List<VRCExpressionsMenu.Control>
                    {
                        new VRCExpressionsMenu.Control
                        {
                            name = folderName,
                            icon = LoadMenuIcon(IconMenu),
                            type = VRCExpressionsMenu.Control.ControlType.SubMenu,
                            subMenu = subMenu
                        }
                    };
                }
                else
                {
                    rootMenu.controls = controlList;
                }

                var installTarget = bs.menuInstallTarget as VRCExpressionsMenu;
                var installedByMa = TryInstallMenuViaModularAvatar(bridgeGo, rootMenu, subMenu, controlList, paramList, folderName, installTarget);
                if (!installedByMa)
                {
                    var prms = ScriptableObject.CreateInstance<VRCExpressionParameters>();
                    prms.parameters = paramList.ToArray();
                    fullController.AddParams(prms);
                    fullController.AddMenu(rootMenu);
                }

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

        private static bool TryInstallMenuViaModularAvatar(
            GameObject bridgeGo,
            VRCExpressionsMenu rootMenu,
            VRCExpressionsMenu subMenu,
            System.Collections.Generic.List<VRCExpressionsMenu.Control> controls,
            System.Collections.Generic.List<VRCExpressionParameters.Parameter> paramList,
            string folderName,
            VRCExpressionsMenu installTarget)
        {
            var installerType = FindTypeAcrossAssemblies("nadena.dev.modular_avatar.core.ModularAvatarMenuInstaller");
            if (installerType == null) return false;

            // 关键：同步挂载 ModularAvatarParameters，确保 MA 的 ParameterAssignerPass 在 FixupExpressionsMenuPass
            // 之前把参数注册进 Avatar 的 ExpressionParameters，防止 MA 误判参数不存在而把菜单控件的参数名清空！
            if (!TryAttachMaParameters(bridgeGo, paramList))
            {
                return false;
            }

            // 若未手动指定目标菜单，且父链上已有 MA Menu Group 或 MA Menu Item (Children)，
            // 直接挂载 MA Menu Item 让 MA 自动收纳进父级子菜单，不重复挂 Menu Installer。
            var menuItemType = FindTypeAcrossAssemblies("nadena.dev.modular_avatar.core.ModularAvatarMenuItem");
            var menuGroupType = FindTypeAcrossAssemblies("nadena.dev.modular_avatar.core.ModularAvatarMenuGroup");

            if (installTarget == null && menuItemType != null && HasParentMaMenuContainer(bridgeGo.transform.parent, menuItemType, menuGroupType))
            {
                if (subMenu != null && !string.IsNullOrEmpty(folderName))
                {
                    var folderGo = new GameObject(folderName);
                    folderGo.transform.SetParent(bridgeGo.transform, false);
                    var itemComp = folderGo.AddComponent(menuItemType);
                    ConfigureMaSubMenuItem(itemComp, folderName, subMenu);
                    return true;
                }

                foreach (var ctrl in controls)
                {
                    var itemGo = new GameObject(ctrl.name);
                    itemGo.transform.SetParent(bridgeGo.transform, false);
                    var itemComp = itemGo.AddComponent(menuItemType);
                    var ctrlParamName = ctrl.type == VRCExpressionsMenu.Control.ControlType.RadialPuppet &&
                                        ctrl.subParameters != null && ctrl.subParameters.Length > 0
                        ? ctrl.subParameters[0]?.name
                        : ctrl.parameter?.name;
                    var matched = paramList.FirstOrDefault(p => p != null && p.name == ctrlParamName);
                    var synced = matched != null ? matched.networkSynced : true;
                    var saved = matched != null ? matched.saved : true;
                    ConfigureMaDirectControlItem(itemComp, ctrl, synced, saved);
                }

                return true;
            }

            // 常规情况：挂载 ModularAvatarMenuInstaller（支持 installTarget 指定目标子菜单，或留空自动并入根菜单并自动分页）
            var installer = bridgeGo.AddComponent(installerType);
            var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            installerType.GetField("menuToAppend", flags)?.SetValue(installer, rootMenu);
            if (installTarget != null)
            {
                installerType.GetField("installTargetMenu", flags)?.SetValue(installer, installTarget);
            }

            return true;
        }

        private static bool TryAttachMaParameters(
            GameObject bridgeGo,
            System.Collections.Generic.List<VRCExpressionParameters.Parameter> paramList)
        {
            var maParamsType = FindTypeAcrossAssemblies("nadena.dev.modular_avatar.core.ModularAvatarParameters");
            var paramConfigType = FindTypeAcrossAssemblies("nadena.dev.modular_avatar.core.ParameterConfig");
            var syncTypeEnum = FindTypeAcrossAssemblies("nadena.dev.modular_avatar.core.ParameterSyncType");
            if (maParamsType == null || paramConfigType == null || syncTypeEnum == null) return false;

            var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var maParams = bridgeGo.GetComponent(maParamsType) ?? bridgeGo.AddComponent(maParamsType);
            var listObj = maParamsType.GetField("parameters", flags)?.GetValue(maParams) as System.Collections.IList;
            if (listObj == null) return false;

            foreach (var p in paramList)
            {
                var cfg = Activator.CreateInstance(paramConfigType);
                SetFieldOrProp(paramConfigType, cfg, "nameOrPrefix", p.name, flags);
                SetFieldOrProp(paramConfigType, cfg, "internalParameter", false, flags);
                SetFieldOrProp(paramConfigType, cfg, "isPrefix", false, flags);
                SetFieldOrProp(paramConfigType, cfg, "localOnly", !p.networkSynced, flags);
                SetFieldOrProp(paramConfigType, cfg, "defaultValue", p.defaultValue, flags);
                SetFieldOrProp(paramConfigType, cfg, "hasExplicitDefaultValue", true, flags);
                SetFieldOrProp(paramConfigType, cfg, "saved", p.saved, flags);

                var syncName = p.valueType == VRCExpressionParameters.ValueType.Bool
                    ? "Bool"
                    : (p.valueType == VRCExpressionParameters.ValueType.Int ? "Int" : "Float");
                SetFieldOrProp(paramConfigType, cfg, "syncType", Enum.Parse(syncTypeEnum, syncName), flags);
                listObj.Add(cfg);
            }

            return true;
        }

        private static bool HasParentMaMenuContainer(Transform start, Type menuItemType, Type menuGroupType)
        {
            for (var tr = start; tr != null; tr = tr.parent)
            {
                if (menuGroupType != null && tr.GetComponent(menuGroupType) != null)
                {
                    return true;
                }

                if (menuItemType != null)
                {
                    var item = tr.GetComponent(menuItemType);
                    if (item != null)
                    {
                        var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                        var sourceObj = menuItemType.GetField("MenuSource", flags)?.GetValue(item);
                        if (sourceObj != null && sourceObj.ToString() == "Children")
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static void ConfigureMaSubMenuItem(Component itemComp, string displayName, VRCExpressionsMenu subMenu)
        {
            var t = itemComp.GetType();
            var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var ctrl = new VRCExpressionsMenu.Control
            {
                name = displayName,
                icon = LoadMenuIcon(IconMenu),
                type = VRCExpressionsMenu.Control.ControlType.SubMenu,
                subMenu = subMenu
            };
            SetFieldOrProp(t, itemComp, "Control", ctrl, flags);

            var sourceField = t.GetField("MenuSource", flags);
            if (sourceField != null && sourceField.FieldType.IsEnum)
            {
                sourceField.SetValue(itemComp, Enum.Parse(sourceField.FieldType, "MenuAsset"));
            }

            SetFieldOrProp(t, itemComp, "isSynced", true, flags);
            SetFieldOrProp(t, itemComp, "isSaved", true, flags);
        }

        private static void ConfigureMaDirectControlItem(Component itemComp, VRCExpressionsMenu.Control ctrl, bool isSynced, bool isSaved)
        {
            var t = itemComp.GetType();
            var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            SetFieldOrProp(t, itemComp, "Control", ctrl, flags);
            SetFieldOrProp(t, itemComp, "isSynced", isSynced, flags);
            SetFieldOrProp(t, itemComp, "isSaved", isSaved, flags);
        }

        private static void SetFieldOrProp(Type t, object target, string name, object value, BindingFlags flags)
        {
            var field = t.GetField(name, flags);
            if (field != null)
            {
                field.SetValue(target, value);
                return;
            }

            var prop = t.GetProperty(name, flags);
            if (prop != null && prop.CanWrite)
            {
                prop.SetValue(target, value);
            }
        }

        private static Type FindTypeAcrossAssemblies(string fullName)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                var type = asm.GetType(fullName, false);
                if (type != null) return type;
            }

            return null;
        }
        private static bool HasSocketOn(GameObject go)
        {
            if (go == null) return false;
            foreach (var component in go.GetComponents<Component>())
            {
                if (component == null) continue;
                if (component.GetType().FullName == "VF.Component.VRCFuryHapticSocket") return true;
                if (component.GetType().Name == "VRCFuryHapticSocket") return true;
            }

            return false;
        }
        private static GameObject ResolveVrcFuryOwner(GameObject socketObject)
        {
            if (socketObject == null) return null;

            for (var tr = socketObject.transform; tr != null; tr = tr.parent)
            {
                var vf = tr.GetComponent("VRCFury");
                if (vf != null) return tr.gameObject;

                var vfModel = tr.GetComponent("VF.Model.VRCFury");
                if (vfModel != null) return tr.gameObject;
            }

            return socketObject;
        }
    }
}
