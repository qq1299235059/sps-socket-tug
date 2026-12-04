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
        /// <summary>当前工程是否可用 Modular Avatar 公开 API。</summary>
        internal static bool IsAvailable
        {
            get
            {
#if SPS_TUG_HAS_MA
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>
        /// 校验并解析目标对象是否为带有 <c>ModularAvatarMenuItem</c> 的场景物体（支持直接传入 GameObject 或组件本身）。
        /// </summary>
        internal static bool TryResolveTargetMenuItemObject(UnityEngine.Object target, out GameObject targetGo)
        {
            targetGo = null;
#if SPS_TUG_HAS_MA
            if (target == null) return false;

            if (target is ModularAvatarMenuItem directItem)
            {
                targetGo = directItem.gameObject;
                return targetGo != null;
            }

            if (target is GameObject go && go.GetComponent<ModularAvatarMenuItem>() != null)
            {
                targetGo = go;
                return true;
            }

            if (target is Component comp && comp.GetComponent<ModularAvatarMenuItem>() != null)
            {
                targetGo = comp.gameObject;
                return true;
            }
#endif
            return false;
        }

        /// <summary>
        /// 枚举指定 Avatar 层级内全部挂载了 <c>ModularAvatarMenuItem</c> 的场景物体（供 Inspector 快速选择菜单使用）。
        /// </summary>
        internal static List<GameObject> FindAllMenuItemObjects(GameObject avatarRoot)
        {
            var results = new List<GameObject>();
#if SPS_TUG_HAS_MA
            if (avatarRoot == null) return results;
            var items = avatarRoot.GetComponentsInChildren<ModularAvatarMenuItem>(true);
            var seen = new HashSet<GameObject>();
            for (var i = 0; i < items.Length; i++)
            {
                if (items[i] == null || items[i].gameObject == null) continue;
                if (seen.Add(items[i].gameObject))
                {
                    results.Add(items[i].gameObject);
                }
            }
#endif
            return results;
        }

        internal static bool TryInstallMenu(
            GameObject bridgeGo,
            GameObject avatarRoot,
            VRCExpressionsMenu rootMenu,
            VRCExpressionsMenu subMenu,
            Texture2D folderIcon,
            List<VRCExpressionsMenu.Control> controls,
            List<VRCExpressionParameters.Parameter> paramList,
            string folderName,
            UnityEngine.Object installTarget)
        {
#if !SPS_TUG_HAS_MA
            return false;
#else
            if (bridgeGo == null || rootMenu == null || paramList == null) return false;

            // 关键：同步挂载 ModularAvatarParameters，确保 MA 的 ParameterAssignerPass 在 FixupExpressionsMenuPass
            // 之前把参数注册进 Avatar 的 ExpressionParameters，防止 MA 误判参数不存在而把菜单控件的参数名清空。
            AttachParameters(bridgeGo, paramList);

            // 模式 1：用户指定了场景中带有 MA Menu Item 的物体 → 直接把本插件菜单安装到该物体所在菜单位置，
            // 并完全忽略该目标 MA Menu Item 上原本写好的设置（类型、标签、图标、参数、子菜单源等）。
            if (TryResolveTargetMenuItemObject(installTarget, out var targetGo))
            {
                if (avatarRoot != null && !targetGo.transform.IsChildOf(avatarRoot.transform))
                {
                    Debug.LogWarning(
                        $"[SPS Socket Tug] MA 目标菜单物体「{targetGo.name}」不在当前 Avatar 层级下，已自动回退为默认菜单安装。");
                }
                else
                {
                    InstallAtTargetMenuItemObject(
                        targetGo, avatarRoot, subMenu, folderIcon, controls, paramList, folderName);
                    return true;
                }
            }

            var targetMenuAsset = installTarget as VRCExpressionsMenu;
            if (installTarget != null && targetMenuAsset == null && !TryResolveTargetMenuItemObject(installTarget, out _))
            {
                Debug.LogWarning(
                    $"[SPS Socket Tug] MA 目标菜单「{installTarget.name}」既不是 VRCExpressionsMenu 资产也不包含 MA Menu Item 组件，已回退为默认菜单安装。");
            }

            // 模式 2：未指定目标菜单且父链上已有 MA Menu Group 或 MA Menu Item (Children)，
            // 直接挂载 MA Menu Item 让 MA 自动收纳进父级子菜单，不重复挂 Menu Installer。
            if (targetMenuAsset == null && HasParentMaMenuContainer(bridgeGo.transform.parent, avatarRoot))
            {
                if (subMenu != null && !string.IsNullOrEmpty(folderName))
                {
                    var folderGo = new GameObject(folderName);
                    folderGo.transform.SetParent(bridgeGo.transform, false);
                    var itemComp = folderGo.AddComponent<ModularAvatarMenuItem>();
                    ApplySubMenuToItem(itemComp, folderName, folderIcon, subMenu);
                    return true;
                }

                foreach (var ctrl in controls)
                {
                    var itemGo = new GameObject(ctrl.name);
                    itemGo.transform.SetParent(bridgeGo.transform, false);
                    var itemComp = itemGo.AddComponent<ModularAvatarMenuItem>();
                    ApplyControlToMenuItem(itemComp, ctrl, paramList);
                }

                return true;
            }

            // 模式 3：常规情况，挂载 ModularAvatarMenuInstaller（支持 VRCExpressionsMenu 目标子菜单，或留空并入根菜单）
            var installer = bridgeGo.AddComponent<ModularAvatarMenuInstaller>();
            installer.menuToAppend = rootMenu;
            if (targetMenuAsset != null)
            {
                installer.installTargetMenu = targetMenuAsset;
            }

            return true;
#endif
        }

#if SPS_TUG_HAS_MA
        private static void InstallAtTargetMenuItemObject(
            GameObject targetGo,
            GameObject avatarRoot,
            VRCExpressionsMenu subMenu,
            Texture2D folderIcon,
            List<VRCExpressionsMenu.Control> controls,
            List<VRCExpressionParameters.Parameter> paramList,
            string folderName)
        {
            var existingItems = targetGo.GetComponents<ModularAvatarMenuItem>();
            var primaryItem = existingItems.Length > 0 ? existingItems[0] : null;
            // 若目标物体意外挂了多个 MA Menu Item，清理多余项确保完全忽略旧设置
            for (var i = 1; i < existingItems.Length; i++)
            {
                if (existingItems[i] != null) Object.DestroyImmediate(existingItems[i]);
            }

            var wrapInFolder = subMenu != null && !string.IsNullOrEmpty(folderName);
            if (wrapInFolder)
            {
                if (primaryItem == null) primaryItem = targetGo.AddComponent<ModularAvatarMenuItem>();
                ApplySubMenuToItem(primaryItem, folderName, folderIcon, subMenu);
            }
            else if (controls != null && controls.Count == 1)
            {
                if (primaryItem == null) primaryItem = targetGo.AddComponent<ModularAvatarMenuItem>();
                ApplyControlToMenuItem(primaryItem, controls[0], paramList);
            }
            else
            {
                // 多控件平铺模式：移除原 MA Menu Item（彻底忽略原设置），
                // 在原位以 MA Menu Group 展开全部控件（且不受目标物体原有无关子物体干扰）。
                if (primaryItem != null) Object.DestroyImmediate(primaryItem);

                var containerGo = new GameObject("__SpsTug_FlatMenuItems");
                containerGo.transform.SetParent(targetGo.transform, false);

                if (controls != null)
                {
                    foreach (var ctrl in controls)
                    {
                        var itemGo = new GameObject(ctrl.name);
                        itemGo.transform.SetParent(containerGo.transform, false);
                        var itemComp = itemGo.AddComponent<ModularAvatarMenuItem>();
                        ApplyControlToMenuItem(itemComp, ctrl, paramList);
                    }
                }

                var existingGroup = targetGo.GetComponent<ModularAvatarMenuGroup>();
                var group = existingGroup != null ? existingGroup : targetGo.AddComponent<ModularAvatarMenuGroup>();
                group.targetObject = containerGo;
                group.enabled = true;
            }

            // 如果目标物体既不在任何父级 MA 菜单容器下，自身又没有启用的 MA Menu Installer，
            // 补挂一个 MA Menu Installer（不设 menuToAppend，MA 会自动读取同物体上的 MenuSource）确保安装进根菜单。
            var existingInstaller = targetGo.GetComponent<ModularAvatarMenuInstaller>();
            var hasOwnInstaller = existingInstaller != null && existingInstaller.enabled;
            var hasParentContainer = HasParentMaMenuContainer(targetGo.transform.parent, avatarRoot);
            if (!hasOwnInstaller && !hasParentContainer)
            {
                var installer = existingInstaller != null
                    ? existingInstaller
                    : targetGo.AddComponent<ModularAvatarMenuInstaller>();
                installer.enabled = true;
                installer.menuToAppend = null;
            }
        }

        private static void ApplySubMenuToItem(
            ModularAvatarMenuItem itemComp,
            string displayName,
            Texture2D icon,
            VRCExpressionsMenu subMenu)
        {
            itemComp.Control = new VRCExpressionsMenu.Control
            {
                name = displayName,
                icon = icon,
                type = VRCExpressionsMenu.Control.ControlType.SubMenu,
                subMenu = subMenu
            };
            itemComp.label = displayName;
            itemComp.MenuSource = SubmenuSource.MenuAsset;
            itemComp.menuSource_otherObjectChildren = null;
            itemComp.isSynced = true;
            itemComp.isSaved = true;
            itemComp.isDefault = false;
            itemComp.automaticValue = false;
            itemComp.enabled = true;
        }

        private static void ApplyControlToMenuItem(
            ModularAvatarMenuItem itemComp,
            VRCExpressionsMenu.Control ctrl,
            List<VRCExpressionParameters.Parameter> paramList)
        {
            var ctrlParamName = ctrl.type == VRCExpressionsMenu.Control.ControlType.RadialPuppet &&
                                ctrl.subParameters != null && ctrl.subParameters.Length > 0
                ? ctrl.subParameters[0]?.name
                : ctrl.parameter?.name;
            var matched = paramList.FirstOrDefault(p => p != null && p.name == ctrlParamName);

            itemComp.Control = ctrl;
            itemComp.label = ctrl.name ?? string.Empty;
            itemComp.MenuSource = SubmenuSource.MenuAsset;
            itemComp.menuSource_otherObjectChildren = null;
            itemComp.isSynced = matched == null || matched.networkSynced;
            itemComp.isSaved = matched == null || matched.saved;
            itemComp.isDefault = false;
            itemComp.automaticValue = false;
            itemComp.enabled = true;
        }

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

        private static bool HasParentMaMenuContainer(Transform start, GameObject avatarRoot)
        {
            for (var tr = start; tr != null; tr = tr.parent)
            {
                if (tr.GetComponent<ModularAvatarMenuGroup>() != null)
                {
                    return true;
                }

                var item = tr.GetComponent<ModularAvatarMenuItem>();
                if (item != null && item.MenuSource == SubmenuSource.Children &&
                    (item.menuSource_otherObjectChildren == null || item.menuSource_otherObjectChildren == tr.gameObject))
                {
                    return true;
                }
            }

            // 兼容外部 MA Menu Item / MA Menu Group 通过 menuSource_otherObjectChildren / targetObject 指向父物体的场景布局
            if (start != null && avatarRoot != null)
            {
                var parentGo = start.gameObject;
                foreach (var item in avatarRoot.GetComponentsInChildren<ModularAvatarMenuItem>(true))
                {
                    if (item != null && item.MenuSource == SubmenuSource.Children &&
                        item.menuSource_otherObjectChildren == parentGo)
                    {
                        return true;
                    }
                }

                foreach (var grp in avatarRoot.GetComponentsInChildren<ModularAvatarMenuGroup>(true))
                {
                    if (grp != null && grp.targetObject == parentGo)
                    {
                        return true;
                    }
                }
            }

            return false;
        }
#endif
    }
}
