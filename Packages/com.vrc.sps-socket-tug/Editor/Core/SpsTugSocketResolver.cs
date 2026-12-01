using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace Vrc.SpsSocketTug.Editor.Core
{
    /// <summary>解析后的 Socket 几何信息（全部位于目标 SkinnedMeshRenderer 的局部空间）。</summary>
    internal sealed class SpsTugSocketInfo
    {
        /// <summary>挂有 VRCFury SPS Socket 组件的物体（VRCFury Inject Parameters 的 sourceObject 必须是它）。</summary>
        public GameObject Owner;

        /// <summary>反射拿到的 Socket 组件（VRCFury 内部类型，故类型不可直接引用）。</summary>
        public Component SocketComponent;

        /// <summary>入口平面中心（渲染器局部空间）。</summary>
        public Vector3 OriginLocal;

        /// <summary>向外拔出方向（渲染器局部空间，已归一化）。</summary>
        public Vector3 OutwardAxisLocal;

        /// <summary>渲染器所在物体的世界缩放（用于 Local 单位与米之间的换算）。</summary>
        public float WorldScale = 1f;

        /// <summary>Socket 的静止参考半径（局部单位），用于唇缘包裹的兜底目标。</summary>
        public float ReferenceRadiusLocal = 0.012f;

        public string DisplayName = "SPS Socket";
    }

    /// <summary>
    /// VRCFury SPS Socket 解析器。
    /// VRCFury 的 <c>VRCFuryHapticSocket</c> 是 internal 类型，因此这里通过类型名反射访问，
    /// 以避免对本包引入 VRCFury 内部程序集的编译期硬依赖。
    /// </summary>
    internal static class SpsTugSocketResolver
    {
        private const string SocketTypeFullName = "VF.Component.VRCFuryHapticSocket";

        private static Type _cachedSocketType;
        private static bool _searched;

        internal static Type FindSocketType()
        {
            // 只缓存成功结果：早期一次失败的查找（例如 VRCFury 程序集还没加载完）
            // 不能把 null 永久缓存下来，否则整个会话都会「找不到 Socket」。
            if (_cachedSocketType != null) return _cachedSocketType;

            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try
                {
                    types = asm.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    types = e.Types.Where(t => t != null).ToArray();
                }
                catch (Exception)
                {
                    continue;
                }

                foreach (var t in types)
                {
                    if (t == null) continue;
                    if (t.FullName == SocketTypeFullName)
                    {
                        _cachedSocketType = t;
                        return _cachedSocketType;
                    }
                }
            }

            // 兜底：部分版本可能改了命名空间，按类型名匹配。
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try
                {
                    types = asm.GetTypes();
                }
                catch (Exception)
                {
                    continue;
                }

                foreach (var t in types)
                {
                    if (t == null || t.Name != "VRCFuryHapticSocket") continue;
                    _cachedSocketType = t;
                    return _cachedSocketType;
                }
            }

            return null;
        }

        internal static Component FindSocketOn(GameObject go)
        {
            if (go == null) return null;
            var type = FindSocketType();
            if (type == null) return null;

            var comp = go.GetComponent(type);
            if (comp != null) return comp;

            // 有些用户会把组件挂在子节点（Socket 锚点）上。
            foreach (var child in go.GetComponentsInChildren(type, true))
            {
                return child;
            }

            // 反过来：用户可能把「Socket 锚点」的父节点拖进来。
            for (var parent = go.transform.parent; parent != null; parent = parent.parent)
            {
                var onParent = parent.GetComponent(type);
                if (onParent != null) return onParent;
            }

            return null;
        }

        /// <summary>
        /// 在组件、其父链、其子链中寻找第一个 SPS Socket。
        /// </summary>
        internal static Component ResolveSocketComponent(SpsSocketTugComponent comp)
        {
            if (comp == null) return null;

            if (comp.targetSpsSocket != null)
            {
                var direct = FindSocketOn(comp.targetSpsSocket);
                if (direct != null) return direct;
            }

            var self = FindSocketOn(comp.gameObject);
            if (self != null) return self;

            for (var parent = comp.transform.parent; parent != null; parent = parent.parent)
            {
                var onParent = FindSocketOn(parent.gameObject);
                if (onParent != null) return onParent;
            }

            var root = comp.transform.root;
            return root != null ? FindSocketOn(root.gameObject) : null;
        }

        internal static bool TryResolve(
            SpsSocketTugComponent comp,
            SkinnedMeshRenderer renderer,
            out SpsTugSocketInfo info,
            out string error)
        {
            info = null;
            error = null;

            var socket = ResolveSocketComponent(comp);
            if (socket == null)
            {
                error = "未找到 VRCFury SPS Socket 组件。请把「目标 SPS Socket」指向挂有 SPS Socket 的物体。";
                return false;
            }

            if (renderer == null)
            {
                error = "未指定目标网格（Target Mesh）。";
                return false;
            }

            var owner = socket.gameObject;
            var tr = socket.transform;

            // VRCFury 的 Socket 支持在 transform 之上再做 position / rotation 偏移。
            var offsetPos = ReadVector3(socket, "position", Vector3.zero);
            var offsetEuler = ReadVector3(socket, "rotation", Vector3.zero);

            var worldPos = tr.position + tr.rotation * offsetPos;
            var worldRot = tr.rotation * Quaternion.Euler(offsetEuler);

            // Socket 的 +Z 指向洞口外侧（插头拔出方向）。
            var worldAxis = (worldRot * Vector3.forward).normalized;

            var t = renderer.transform;
            var scale = Mathf.Abs(t.lossyScale.x);
            if (scale <= 1e-6f) scale = 1f;

            var infoResult = new SpsTugSocketInfo
            {
                Owner = owner,
                SocketComponent = socket,
                OriginLocal = t.InverseTransformPoint(worldPos),
                OutwardAxisLocal = t.InverseTransformDirection(worldAxis).normalized,
                WorldScale = scale,
                ReferenceRadiusLocal = Mathf.Max(0.002f, comp.geometry.entryRadius),
                DisplayName = owner.name
            };

            info = infoResult;
            return true;
        }

        /// <summary>
        /// 自动极性判定：用遮罩区内顶点的平均表面法线与 Socket 轴向比较，
        /// 保证「向外」永远指向身体外侧（避免用户把 Socket 转了 180° 时洞口向内塌陷）。
        /// </summary>
        internal static void ApplyAutoPolarity(SpsTugSocketInfo info, SpsTugMask mask, Mesh mesh, Transform rendererTransform)
        {
            if (info == null || mask == null || mesh == null || rendererTransform == null) return;

            var vertices = mesh.vertices;
            var normals = mesh.normals;
            if (vertices.Length == 0 || normals.Length != vertices.Length) return;

            var uvs = mesh.uv;
            if (uvs.Length != vertices.Length) return;

            var sum = Vector3.zero;
            var weight = 0f;
            var step = Mathf.Max(1, vertices.Length / 200000);
            for (var i = 0; i < vertices.Length; i += step)
            {
                var uv = uvs[i];
                var pull = mask.SamplePull(uv.x, uv.y);
                if (pull < 0.5f) continue;

                var worldNormal = rendererTransform.TransformDirection(normals[i]).normalized;
                sum += worldNormal * pull;
                weight += pull;
            }

            if (weight <= 1e-5f) return;

            var bodyNormalLocal = rendererTransform.InverseTransformDirection((sum / weight).normalized).normalized;
            if (Vector3.Dot(bodyNormalLocal, info.OutwardAxisLocal) < 0f)
            {
                info.OutwardAxisLocal = -info.OutwardAxisLocal;
            }
        }

        private static Vector3 ReadVector3(Component component, string fieldName, Vector3 fallback)
        {
            if (component == null) return fallback;
            var type = component.GetType();
            var field = type.GetField(fieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (field != null && field.FieldType == typeof(Vector3))
            {
                return (Vector3)field.GetValue(component);
            }

            var prop = type.GetProperty(fieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (prop != null && prop.PropertyType == typeof(Vector3) && prop.CanRead)
            {
                return (Vector3)prop.GetValue(component);
            }

            return fallback;
        }

        /// <summary>枚举当前 Avatar 下所有 SPS Socket（供 Inspector 快捷下拉选择）。</summary>
        internal static List<Component> FindAllSocketsInAvatar(GameObject avatarRoot)
        {
            var result = new List<Component>();
            var type = FindSocketType();
            if (type == null || avatarRoot == null) return result;

            result.AddRange(avatarRoot.GetComponentsInChildren(type, true));
            return result;
        }
    }
}
