using System;
using System.Collections.Generic;
using UnityEngine;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.CommonMesh
{
    /// <summary>
    /// In-Place Submesh Split（原地子材质切分）的网格手术实现。
    ///
    /// 契约要点（docs/03 §1.1）：
    ///  · 只操作克隆网格，绝不触碰用户的源 FBX；
    ///  · 纯索引手术（index-only surgery）：顶点 / 法线 / 切线 / 骨骼权重 / UV / 形态键一个字节都不动，
    ///    因此原网格的蒙皮结果、形态键、光照探针、Anchor Override、包围盒全部天然继承，零色差；
    ///  · 命中遮罩（Tess 通道大于 0.001）的三角面 = 核心区，再向外扩一圈共享顶点的相邻三角面 = 安全缓冲环。
    ///    由于「只要某个三角面有任一顶点权重超标，它必然属于核心区」，因此缓冲环三角面的三个顶点
    ///    必然全部落在遮罩为 0 的区域 —— 切分集合最外边界边上的两个端点权重恒为 0，
    ///    着色器在该边上的细分因子恒为 1.0、位移恒为 0，与未切分的身体子网格逐位（bit-exact）重合。
    /// </summary>
    internal static class SubmeshIsolationProcessor
    {
        /// <summary>
        /// 遮罩激活阈值（与 docs/03 §1.1 的 0.001 一致）。
        /// 着色器端的外圈密封阈值必须严格大于本值，才能保证边界位移为精确 0。
        /// </summary>
        public const float ActiveTessEpsilon = 0.001f;

        /// <summary>切分计划：纯数据，不含任何副作用，可安全用于 CanApply 阶段的预检。</summary>
        internal sealed class SplitPlan
        {
            public bool Success;
            public string Reason;

            /// <summary>被切分的原始 Submesh 索引。</summary>
            public int SubmeshIndex;

            /// <summary>留在原 Submesh 的三角面索引（未命中遮罩的身体区）。</summary>
            public int[] RemainingTriangles;

            /// <summary>被移动到新追加 Submesh 的三角面索引（核心区 + 一圈安全缓冲环）。</summary>
            public int[] IsolatedTriangles;

            /// <summary>核心区三角面数（至少一个顶点遮罩超过阈值）。</summary>
            public int CoreTriangleCount;

            /// <summary>缓冲环三角面数（被一圈扩展进来、三个顶点遮罩全为 0 的三角面）。</summary>
            public int RingTriangleCount;

            /// <summary>被切分 Submesh 的三角面总数。</summary>
            public int TotalTriangleCount;

            /// <summary>边界顶点权重超标数量（正常情况下必须为 0，用于构建期诊断）。</summary>
            public int BoundaryLeakVertices;

            public int IsolatedTriangleCount => IsolatedTriangles != null ? IsolatedTriangles.Length / 3 : 0;
            public int RemainingTriangleCount => RemainingTriangles != null ? RemainingTriangles.Length / 3 : 0;

            public string Describe()
            {
                return $"Submesh {SubmeshIndex}：共 {TotalTriangleCount} 面 → 动态区 {IsolatedTriangleCount} 面" +
                       $"（核心 {CoreTriangleCount} + 缓冲环 {RingTriangleCount}），静止区 {RemainingTriangleCount} 面";
            }
        }

        /// <summary>
        /// 轻量预检：目标 Submesh 是否至少有一个三角面被遮罩命中。
        /// 用最小分配 + 提前退出的方式，专门给 CanApply 用（避免在路由阶段做完整邻接表构建）。
        /// </summary>
        public static bool HasActiveCoverage(Mesh mesh, SpsTugMask mask, int submeshIndex, out string reason)
        {
            reason = null;

            if (mesh == null)
            {
                reason = "目标网格为空";
                return false;
            }

            if (mask == null)
            {
                reason = "遮罩贴图未成功解码";
                return false;
            }

            var subMeshCount = mesh.subMeshCount;
            if (subMeshCount <= 0)
            {
                reason = "目标网格没有任何 Submesh";
                return false;
            }

            if (submeshIndex < 0 || submeshIndex >= subMeshCount)
            {
                reason = $"目标 Submesh 索引越界（{submeshIndex} / 共 {subMeshCount} 个）";
                return false;
            }

            var vertexCount = mesh.vertexCount;
            var uv = mesh.uv;
            if (uv == null || uv.Length != vertexCount || vertexCount == 0)
            {
                reason = "目标网格缺少 UV0（着色器需要 UV0 采样遮罩贴图）";
                return false;
            }

            var triangles = mesh.GetTriangles(submeshIndex);
            if (triangles == null || triangles.Length < 3)
            {
                reason = "目标 Submesh 没有三角面";
                return false;
            }

            for (var i = 0; i < triangles.Length; i += 3)
            {
                for (var k = 0; k < 3; k++)
                {
                    var vi = triangles[i + k];
                    if (vi < 0 || vi >= vertexCount) continue;

                    var uv0 = uv[vi];
                    if (mask.SampleTess(uv0.x, uv0.y) > ActiveTessEpsilon)
                    {
                        return true;
                    }
                }
            }

            reason = "遮罩在该 Submesh 上没有命中任何三角面（B/蓝通道全为 0，或网格 UV 与遮罩不匹配）";
            return false;
        }

        /// <summary>
        /// 构建切分计划（无副作用）。失败时 <see cref="SplitPlan.Reason"/> 为中文原因。
        /// </summary>
        public static SplitPlan BuildPlan(Mesh mesh, SpsTugMask mask, int submeshIndex)
        {
            var plan = new SplitPlan { Success = false, SubmeshIndex = submeshIndex };

            if (mesh == null)
            {
                plan.Reason = "目标网格为空";
                return plan;
            }

            if (mask == null)
            {
                plan.Reason = "遮罩贴图未成功解码";
                return plan;
            }

            var subMeshCount = mesh.subMeshCount;
            if (subMeshCount <= 0)
            {
                plan.Reason = "目标网格没有任何 Submesh";
                return plan;
            }

            if (submeshIndex < 0 || submeshIndex >= subMeshCount)
            {
                plan.Reason = $"目标 Submesh 索引越界（{submeshIndex} / 共 {subMeshCount} 个）";
                return plan;
            }

            var vertexCount = mesh.vertexCount;
            var uv = mesh.uv;
            if (uv == null || uv.Length != vertexCount || vertexCount == 0)
            {
                plan.Reason = "目标网格缺少 UV0（着色器需要 UV0 采样遮罩贴图）";
                return plan;
            }

            var triangles = mesh.GetTriangles(submeshIndex);
            if (triangles == null || triangles.Length < 3)
            {
                plan.Reason = "目标 Submesh 没有三角面";
                return plan;
            }

            var triangleCount = triangles.Length / 3;
            plan.TotalTriangleCount = triangleCount;

            for (var i = 0; i < triangles.Length; i++)
            {
                var vi = triangles[i];
                if (vi < 0 || vi >= vertexCount)
                {
                    plan.Reason = "目标 Submesh 的三角面索引越界（网格数据损坏，请检查该网格）";
                    return plan;
                }
            }

            // ---- 1. 逐顶点采样 Tess 通道（缓存，避免同一顶点重复双线性采样）----
            var vertexTess = new Dictionary<int, float>(Mathf.Min(vertexCount, 16384));

            // ---- 2. 标记核心区：只要有任一顶点权重超标 ----
            var core = new bool[triangleCount];
            var coreCount = 0;
            for (var t = 0; t < triangleCount; t++)
            {
                var i0 = triangles[t * 3];
                var i1 = triangles[t * 3 + 1];
                var i2 = triangles[t * 3 + 2];
                if (TessAt(vertexTess, mask, uv, i0) > ActiveTessEpsilon
                    || TessAt(vertexTess, mask, uv, i1) > ActiveTessEpsilon
                    || TessAt(vertexTess, mask, uv, i2) > ActiveTessEpsilon)
                {
                    core[t] = true;
                    coreCount++;
                }
            }

            if (coreCount == 0)
            {
                plan.Reason = "遮罩在该 Submesh 上没有命中任何三角面（B/蓝通道全为 0，或网格 UV 与遮罩不匹配）";
                return plan;
            }

            plan.CoreTriangleCount = coreCount;

            // ---- 3. 顶点 → 三角面邻接表（计数排序，O(n)，10 万顶点也不会退化）----
            var vertexStart = new int[vertexCount + 1];
            for (var i = 0; i < triangles.Length; i++)
            {
                vertexStart[triangles[i] + 1]++;
            }

            for (var v = 0; v < vertexCount; v++)
            {
                vertexStart[v + 1] += vertexStart[v];
            }

            var cursor = new int[vertexCount];
            Array.Copy(vertexStart, cursor, vertexCount);
            var adjacency = new int[triangles.Length];
            for (var t = 0; t < triangleCount; t++)
            {
                for (var k = 0; k < 3; k++)
                {
                    var v = triangles[t * 3 + k];
                    adjacency[cursor[v]++] = t;
                }
            }

            // ---- 4. 一圈安全缓冲环扩展（与核心区共享任一顶点即并入）----
            var isolated = (bool[])core.Clone();
            for (var t = 0; t < triangleCount; t++)
            {
                if (!core[t]) continue;
                for (var k = 0; k < 3; k++)
                {
                    var v = triangles[t * 3 + k];
                    var start = vertexStart[v];
                    var end = vertexStart[v + 1];
                    for (var j = start; j < end; j++)
                    {
                        isolated[adjacency[j]] = true;
                    }
                }
            }

            // ---- 5. 拆分索引缓冲（保持原始三角面顺序，结果确定性可复现）----
            var isolatedList = new List<int>(coreCount * 6);
            var remainingList = new List<int>(triangles.Length);
            var ringCount = 0;
            for (var t = 0; t < triangleCount; t++)
            {
                var target = isolated[t] ? isolatedList : remainingList;
                if (isolated[t] && !core[t]) ringCount++;
                target.Add(triangles[t * 3]);
                target.Add(triangles[t * 3 + 1]);
                target.Add(triangles[t * 3 + 2]);
            }

            plan.RingTriangleCount = ringCount;
            plan.IsolatedTriangles = isolatedList.ToArray();
            plan.RemainingTriangles = remainingList.ToArray();

            // ---- 6. 诊断：边界顶点权重必须为 0（否则说明遮罩与网格拓扑不匹配，接缝可能拉裂）----
            plan.BoundaryLeakVertices = CountBoundaryLeaks(triangles, isolated, triangleCount, vertexCount,
                t => TessAt(vertexTess, mask, uv, t));

            if (plan.IsolatedTriangles.Length == 0 || plan.RemainingTriangles.Length == 0)
            {
                // 极端情况：整个 Submesh 都在遮罩内（或全部不在）。此时不做切分也能正确工作，
                // 由调用方决定是「整体换材质」还是走回退路径；这里只给出说明，不算失败。
                plan.Reason = plan.RemainingTriangles.Length == 0
                    ? "遮罩覆盖了整个 Submesh，将整体切换为细分材质（无静止区）"
                    : "未提取到任何三角面";
            }

            plan.Success = true;
            return plan;
        }

        /// <summary>
        /// 把计划落地到克隆网格上（纯索引手术）。返回：最终承载「动态拉伸三角面」的 Submesh 索引。
        /// 若整个 Submesh 都在遮罩内，则复用原子网格索引（不新增 Submesh 槽）。
        /// </summary>
        public static int Apply(Mesh mesh, SplitPlan plan)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            if (plan == null || !plan.Success)
            {
                throw new InvalidOperationException("SpsTug 子网格切分计划无效，无法应用。");
            }

            var originalIndex = Mathf.Clamp(plan.SubmeshIndex, 0, Mathf.Max(0, mesh.subMeshCount - 1));

            if (plan.RemainingTriangles == null || plan.RemainingTriangles.Length == 0)
            {
                // 整块都参与细分：原地覆盖索引，并把材质槽也换掉，不新增 Submesh。
                mesh.SetTriangles(plan.IsolatedTriangles, originalIndex, false);
                return originalIndex;
            }

            var newIndex = mesh.subMeshCount;
            mesh.subMeshCount = newIndex + 1;

            mesh.SetTriangles(plan.RemainingTriangles, originalIndex, false);
            mesh.SetTriangles(plan.IsolatedTriangles, newIndex, false);

            return newIndex;
        }

        private static int CountBoundaryLeaks(
            int[] triangles,
            bool[] isolated,
            int triangleCount,
            int vertexCount,
            Func<int, float> tessAt)
        {
            var inIsolated = new bool[vertexCount];
            var inRemaining = new bool[vertexCount];

            for (var t = 0; t < triangleCount; t++)
            {
                var target = isolated[t] ? inIsolated : inRemaining;
                target[triangles[t * 3]] = true;
                target[triangles[t * 3 + 1]] = true;
                target[triangles[t * 3 + 2]] = true;
            }

            var leaks = 0;
            for (var v = 0; v < vertexCount; v++)
            {
                if (inIsolated[v] && inRemaining[v] && tessAt(v) > ActiveTessEpsilon)
                {
                    leaks++;
                }
            }

            return leaks;
        }

        private static float TessAt(Dictionary<int, float> cache, SpsTugMask mask, Vector2[] uv, int vertexIndex)
        {
            if (cache.TryGetValue(vertexIndex, out var cached))
            {
                return cached;
            }

            var uv0 = uv[vertexIndex];
            var value = mask.SampleTess(uv0.x, uv0.y);
            cache[vertexIndex] = value;
            return value;
        }
    }
}
