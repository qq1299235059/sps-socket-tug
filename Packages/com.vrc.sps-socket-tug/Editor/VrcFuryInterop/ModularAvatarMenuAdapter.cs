using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;
#if SPS_TUG_HAS_MA
using nadena.dev.modular_avatar.core;
#endif

namespace Vrc.SpsSocketTug.Editor.VrcFuryInterop
{
    /// <summary>
    /// Modular Avatar 菜单与参数适配器。
    /// 当工程安装 Modular Avatar（<c>SPS_TUG_HAS_MA</c>）时直接调用公开强类型 API（零反射），
    /// 并始终同步挂载 <c>ModularAvatarParameters</c>，防止 MA 的 <c>FixupExpressionsMenuPass</c>
    /// 在 VRCFury 合并参数前清空菜单控件的参数名。
    /// </summary>
    internal static class ModularAvatarMenuAdapter
    {
        internal static bool TryInstallMenu(
            GameObject bridgeGo,
            VRCExpressionsMenu rootMenu,
            VRCExpressionsMenu subMenu,
            Texture2D folderIcon,
            List<VRCExpressionsMenu.Control> controls,
            List<VRCExpressionParameters.Parameter> paramList,
            string folderName,
            VRCExpressionsMenu installTarget)
        {
#if !SPS_TUG_HAS_MA
            return false;
#else
            if (bridgeGo == null || rootMenu == null || paramList == null) return false;

            // 关键：同步挂载 ModularAvatarParameters，确保 MA 的 ParameterAssignerPass 在 FixupExpressionsMenuPass
            // 之前把参数注册进 Avatar 的 ExpressionParameters，防止 MA 误判参数不存在而把菜单控件的参数名清空。
            AttachParameters(bridgeGo, paramList);

            // 若未手动指定目标菜单，且父链上已有 MA Menu Group 或 MA Menu Item (Children)，
            // 直接挂载 MA Menu Item 让 MA 自动收纳进父级子菜单，不重复挂 Menu Installer。
            if (installTarget == null && HasParentMaMenuContainer(bridgeGo.transform.parent))
            {
                if (subMenu != null && !string.IsNullOrEmpty(folderName))
                {
                    var folderGo = new GameObject(folderName);
                    folderGo.transform.SetParent(bridgeGo.transform, false);
                    var itemComp = folderGo.AddComponent<ModularAvatarMenuItem>();
                    itemComp.Control = new VRCExpressionsMenu.Control
                    {
                        name = folderName,
                        icon = folderIcon,
                        type = VRCExpressionsMenu.Control.ControlType.SubMenu,
                        subMenu = subMenu
                    };
                    itemComp.MenuSource = SubmenuSource.MenuAsset;
                    itemComp.isSynced = true;
                    itemComp.isSaved = true;
                    return true;
                }

                foreach (var ctrl in controls)
                {
                    var itemGo = new GameObject(ctrl.name);
                    itemGo.transform.SetParent(bridgeGo.transform, false);
                    var itemComp = itemGo.AddComponent<ModularAvatarMenuItem>();
                    var ctrlParamName = ctrl.type == VRCExpressionsMenu.Control.ControlType.RadialPuppet &&
                                        ctrl.subParameters != null && ctrl.subParameters.Length > 0
                        ? ctrl.subParameters[0]?.name
                        : ctrl.parameter?.name;
                    var matched = paramList.FirstOrDefault(p => p != null && p.name == ctrlParamName);
                    itemComp.Control = ctrl;
                    itemComp.isSynced = matched == null || matched.networkSynced;
                    itemComp.isSaved = matched == null || matched.saved;
                }

                return true;
            }

            // 常规情况：挂载 ModularAvatarMenuInstaller（支持 installTarget 指定目标子菜单，或留空自动并入根菜单并自动分页）
            var installer = bridgeGo.AddComponent<ModularAvatarMenuInstaller>();
            installer.menuToAppend = rootMenu;
            if (installTarget != null)
            {
                installer.installTargetMenu = installTarget;
            }

            return true;
#endif
        }

#if SPS_TUG_HAS_MA
        private static void AttachParameters(
            GameObject bridgeGo,
            List<VRCExpressionParameters.Parameter> paramList)
        {
            var maParams = bridgeGo.GetComponent<ModularAvatarParameters>()
                           ?? bridgeGo.AddComponent<ModularAvatarParameters>();
            if (maParams.parameters == null)
            {
                maParams.parameters = new List<ParameterConfig>();
            }

            foreach (var p in paramList)
            {
                if (p == null || string.IsNullOrEmpty(p.name)) continue;

                var syncType = p.valueType == VRCExpressionParameters.ValueType.Bool
                    ? ParameterSyncType.Bool
                    : (p.valueType == VRCExpressionParameters.ValueType.Int
                        ? ParameterSyncType.Int
                        : ParameterSyncType.Float);

                maParams.parameters.Add(new ParameterConfig
                {
                    nameOrPrefix = p.name,
                    internalParameter = false,
                    isPrefix = false,
                    localOnly = !p.networkSynced,
                    defaultValue = p.defaultValue,
                    hasExplicitDefaultValue = true,
                    saved = p.saved,
                    syncType = syncType
                });
            }
        }

        private static bool HasParentMaMenuContainer(Transform start)
        {
            for (var tr = start; tr != null; tr = tr.parent)
            {
                if (tr.GetComponent<ModularAvatarMenuGroup>() != null)
                {
                    return true;
                }

                var item = tr.GetComponent<ModularAvatarMenuItem>();
                if (item != null && item.MenuSource == SubmenuSource.Children)
                {
                    return true;
                }
            }

            return false;
        }
#endif
    }
}
