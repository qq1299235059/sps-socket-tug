using System;
using System.Collections.Generic;
using UnityEngine;

namespace Vrc.SpsSocketTug.Editor.Core
{
    /// <summary>网格相关的通用工具（克隆、子网格定位、顶点安全读取）。</summary>
    internal static class SpsTugMeshUtil
    {
        public static bool IsReadable(Mesh mesh)
        {
            if (mesh == null) return false;
            try
            {
                var _ = mesh.vertices;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// 按 UV 遮罩选出「遮罩真正覆盖的那个 Submesh（材质槽）」。
        /// 判据：先用「单三角形内三顶点的平均遮罩值」的峰值（洞口唇缘一定是满权重三角形，
        /// 峰值最能代表该槽是否真的在变形区），峰值相同再比总和。
        /// 只用总和会被「面积很大但只是擦到一点衰减」的槽抢走。
        /// </summary>
        public static int FindActiveSubmesh(Mesh mesh, SpsTugMask mask, int fallback)
        {
            if (mesh == null || mask == null) return fallback;
            if (mesh.subMeshCount <= 1) return 0;

            var uvs = mesh.uv;
            var vertices = mesh.vertices;
            if (uvs.Length != vertices.Length) return fallback;

            var best = fallback;
            var bestPeak = -1f;
            var bestTotal = -1f;

            for (var sub = 0; sub < mesh.subMeshCount; sub++)
            {
                var triangles = mesh.GetTriangles(sub);
                var total = 0f;
                var peak = 0f;
                for (var i = 0; i + 2 < triangles.Length; i += 3)
                {
                    var a = triangles[i];
                    var b = triangles[i + 1];
                    var c = triangles[i + 2];
                    if (a >= uvs.Length || b >= uvs.Length || c >= uvs.Length) continue;

                    var sa = mask.SampleTess(uvs[a].x, uvs[a].y);
                    var sb = mask.SampleTess(uvs[b].x, uvs[b].y);
                    var sc = mask.SampleTess(uvs[c].x, uvs[c].y);

                    var sum = sa + sb + sc;
                    total += sum;
                    var avg = sum / 3f;
                    if (avg > peak) peak = avg;
                }

                if (peak > bestPeak || (Mathf.Approximately(peak, bestPeak) && total > bestTotal))
                {
                    bestPeak = peak;
                    bestTotal = total;
                    best = sub;
                }
            }

            return best;
        }

        /// <summary>克隆网格，确保后续修改绝对不触碰用户的源 FBX 资产。</summary>
        public static Mesh Clone(Mesh source, string nameSuffix)
        {
            if (source == null) return null;
            var clone = UnityEngine.Object.Instantiate(source);
            clone.name = $"{source.name}{nameSuffix}";
            return clone;
        }

        /// <summary>把世界坐标方向转换到某个渲染器的局部空间（并归一化）。</summary>
        public static Vector3 WorldDirToLocal(Transform target, Vector3 worldDir)
        {
            var local = target.InverseTransformDirection(worldDir);
            return local.sqrMagnitude > 1e-12f ? local.normalized : Vector3.forward;
        }

        /// <summary>材质是否明确带描边 Pass（供 Inspector 诊断与 Pass 注入范围提示）。</summary>
        public static bool HasOutlinePass(Shader shader)
        {
            if (shader == null) return false;
            var name = shader.name ?? string.Empty;
            if (name.IndexOf("Outline", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }
    }
}
