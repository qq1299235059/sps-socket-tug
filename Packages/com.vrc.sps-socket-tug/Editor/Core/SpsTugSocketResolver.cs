using System;
using System.Collections.Generic;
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
    /// 所有 VRCFury 内部类型反射统一经由 <see cref="VrcFuryReflectionAdapter"/> 访问与校验。
    /// </summary>
    internal static class SpsTugSocketResolver
    {
        internal static Type FindSocketType()
        {
            return VrcFuryReflectionAdapter.FindSocketType();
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
            VrcFuryReflectionAdapter.TryReadSocketOffsets(socket, out var offsetPos, out var offsetEuler);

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
