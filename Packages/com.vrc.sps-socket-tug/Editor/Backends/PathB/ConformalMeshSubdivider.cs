using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.Backends.PathB
{
    /// <summary>
    /// 无裂缝自适应局部细分器（红绿共形细分 / Red-Green Adaptive Conformal Subdivision）。
    ///
    /// 算法要点（与 docs/05 §1 严格一致）：
    ///  · 对**整张网格的全部 submesh** 逐三角形分类：三个顶点中任一顶点的 UV0 处
    ///    <see cref="SpsTugMask.SampleTess(float,float)"/> &gt; 0.01 即为「活动三角形」（红色）；
    ///  · 活动三角形做 1 拆 4 红色细分；与活动区相邻、只被分裂了 1~2 条边的三角形做
    ///    1 拆 2 / 1 拆 3 绿色缝合，因此**不产生任何 T 型顶点**，网格保持水密；
    ///  · 边中点以 (minIndex,maxIndex) 为键全局共享，相邻三角形复用同一个中点顶点——
    ///    这是无裂缝的根本保证；
    ///  · 每层只让「红色三角形的子三角形」继续参与下一层细分，绿色过渡三角形永远不会变成红色，
    ///    所以细分范围严格贴合遮罩，不会向外蔓延；
    ///  · 每个新顶点同步插值 position（含可选 Phong 圆润）/ normal / tangent / UV0~UV7 / color，
    ///    并按 docs/05 §1.2 合并骨骼权重（同骨骼求和 → 取前 4 → 归一化到精确 1）；
    ///  · 既有全部 BlendShape 的每一帧 deltaVertices/deltaNormals/deltaTangents 同步线性插值扩展，
    ///    拓扑完成后 ClearBlendShapes + 逐帧 AddBlendShapeFrame 写回，身体原有的表情/缩骨形态键不会丢。
    ///
    /// 输入 <paramref name="source"/> 已经是调用方拥有的克隆网格，因此这里**就地重建并返回同一个对象**
    /// （不会泄漏中间网格、也不会触碰用户的 FBX 资产）；任何失败都会在修改网格之前返回原网格。
    /// </summary>
    internal static class ConformalMeshSubdivider
    {
        // ---- 可调参数 ----
        /// <summary>判定三角形是否处于细分区的 Tess 通道阈值（与 docs/05 一致）。</summary>
        private const float TessActiveThreshold = 0.01f;

        /// <summary>Phong 圆润强度：切平面投影均值与线性中点混合的比例（较小值，避免过度鼓包）。</summary>
        private const float PhongRoundingBlend = 0.25f;

        /// <summary>细分层数上限（docs/05：1~3）。</summary>
        private const int MaxLevels = 3;

        /// <summary>细分后顶点数安全上限（约 200 万，超过则停止继续细分，保证不炸内存）。</summary>
        private const int MaxVertexBudget = 2000000;

        /// <summary>需要同步保留的形态键数据内存上限（超过则停止继续细分）。</summary>
        private const long MaxBlendShapeBytes = 900L * 1024L * 1024L;

        /// <summary>Unity 的 UV 通道数（uv、uv2 … uv8 共 8 条）。</summary>
        private const int UvChannelCount = 8;

        // ---- 三角形颜色标记 ----
        private const byte KindStatic = 0; // 原网格中始终未受影响的三角形
        private const byte KindRed = 1;    // 活动区三角形（继续参与下一层细分）
        private const byte KindGreen = 2;  // 绿色过渡三角形（永不继续细分，但会被继续缝合）

        private struct Tri
        {
            public int A;
            public int B;
            public int C;
            public int Sub; // 所属 submesh（绿色缝合子三角形继承父三角形的 submesh）
            public byte Kind;
        }

        // ==================================================================
        // 入口
        // ==================================================================

        /// <summary>
        /// 对 <paramref name="source"/> 做红绿共形局部细分。返回的网格可能是同一个对象（就地重建）。
        /// <paramref name="levels"/> 为 0 或 mask 为 null 时原样返回。
        /// </summary>
        public static Mesh Subdivide(Mesh source, SpsTugMask mask, int levels, int submeshFilter = -1)
        {
            if (source == null) return null;
            if (mask == null || levels <= 0) return source;

            levels = Mathf.Clamp(levels, 0, MaxLevels);
            if (levels == 0) return source;

            try
            {
                return SubdivideInternal(source, mask, levels, submeshFilter);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[SPS Tug] 共形细分过程中出现异常，已放弃本次细分并保留原网格：" + e.GetType().Name + " - " + e.Message + "\n" + e.StackTrace);
                return source;
            }
        }

        private static Mesh SubdivideInternal(Mesh source, SpsTugMask mask, int levels, int submeshFilter)
        {
            if (!TryReadStreams(source, out var streams, out var streamError))
            {
                Debug.LogWarning("[SPS Tug] 共形细分已跳过（" + streamError + "），继续使用原始网格。");
                return source;
            }

            var sourceVertexCount = streams.VertexCount;
            var submeshCount = Mathf.Max(0, source.subMeshCount);

            var subTopologies = new MeshTopology[submeshCount];
            var subIndices = new int[submeshCount][];
            for (var sub = 0; sub < submeshCount; sub++)
            {
                subTopologies[sub] = source.GetTopology(sub);
                var indices = source.GetIndices(sub);
                subIndices[sub] = indices ?? new int[0];
            }

            var totalShapeFrames = 0;
            for (var shape = 0; shape < source.blendShapeCount; shape++)
            {
                totalShapeFrames += source.GetBlendShapeFrameCount(shape);
            }

            // ---- 逐顶点采样遮罩（Tess 通道），三角形分类只需比较三次 ----
            var uv0 = streams.Uvs[0];
            var vertexTess = new float[sourceVertexCount];
            for (var i = 0; i < sourceVertexCount; i++)
            {
                // 只细分「过渡带」：m=1（整体平移）与 m=0（完全不动）都不需要加密，真正露棱角的是 0<m<1，用 4m(1-m) 做带通
                vertexTess[i] = mask.SampleTessBand(uv0[i].x, uv0[i].y);
            }

            // ---- 构建初始三角形汤（跨全部 submesh，保留各自归属） ----
            var triangles = new List<Tri>(Mathf.Max(64, sourceVertexCount * 2));
            var originalTriangleCount = 0;
            var skippedInvalid = 0;
            var skippedDegenerate = 0;
            var nonTriangleSubmeshes = 0;
            var activeTriangleCount = 0;

            for (var sub = 0; sub < submeshCount; sub++)
            {
                if (subTopologies[sub] != MeshTopology.Triangles)
                {
                    if (subIndices[sub].Length > 0) nonTriangleSubmeshes++;
                    continue;
                }

                var indices = subIndices[sub];
                for (var i = 0; i + 2 < indices.Length; i += 3)
                {
                    originalTriangleCount++;
                    var a = indices[i];
                    var b = indices[i + 1];
                    var c = indices[i + 2];

                    // 越界索引直接丢弃整片三角形（比 clamp 更安全：clamp 会产生错位几何）。
                    if (a < 0 || b < 0 || c < 0 || a >= sourceVertexCount || b >= sourceVertexCount || c >= sourceVertexCount)
                    {
                        skippedInvalid++;
                        continue;
                    }

                    if (a == b || b == c || c == a)
                    {
                        skippedDegenerate++;
                        continue;
                    }

                    var subAllowed = submeshFilter < 0 || sub == submeshFilter;
                    var active = subAllowed && (vertexTess[a] > TessActiveThreshold
                                                || vertexTess[b] > TessActiveThreshold
                                                || vertexTess[c] > TessActiveThreshold);

                    if (active) activeTriangleCount++;

                    triangles.Add(new Tri
                    {
                        A = a,
                        B = b,
                        C = c,
                        Sub = sub,
                        Kind = active ? KindRed : KindStatic
                    });
                }
            }

            if (skippedInvalid > 0 || skippedDegenerate > 0)
            {
                Debug.LogWarning("[SPS Tug] 共形细分：已跳过 " + skippedInvalid + " 个越界索引三角形、" + skippedDegenerate + " 个退化三角形。");
            }

            if (triangles.Count == 0)
            {
                Debug.LogWarning("[SPS Tug] 共形细分已跳过：网格中没有可用的三角形（非三角形拓扑的 submesh 数量：" + nonTriangleSubmeshes + "）。");
                return source;
            }

            if (activeTriangleCount == 0)
            {
                Debug.Log("[SPS Tug] 共形细分已跳过：遮罩 Tess 通道在 UV0 上没有超过阈值 " + TessActiveThreshold + " 的区域，保留原始拓扑。");
                return source;
            }

            // ---- 多层红绿细分 ----
            var midpointA = new List<int>(512);
            var midpointB = new List<int>(512);
            var edgeMidpoints = new Dictionary<long, int>(1024);

            var finalTriangles = RunLevels(
                triangles,
                sourceVertexCount,
                levels,
                totalShapeFrames,
                midpointA,
                midpointB,
                edgeMidpoints,
                out var levelsApplied,
                out var budgetMessage);

            if (levelsApplied == 0)
            {
                Debug.LogWarning("[SPS Tug] 共形细分已跳过：未执行任何一层细分（" + (budgetMessage ?? "没有活动三角形") + "）。");
                return source;
            }

            if (budgetMessage != null)
            {
                Debug.LogWarning("[SPS Tug] 共形细分在第 " + levelsApplied + " 层提前停止：" + budgetMessage);
            }

            if (midpointA.Count == 0)
            {
                Debug.LogWarning("[SPS Tug] 共形细分已跳过：没有生成任何边中点。");
                return source;
            }

            var newVertexCount = sourceVertexCount + midpointA.Count;

            // ---- 顶点流扩展（全部在修改网格之前完成，失败可以安全回退） ----
            var extended = ExtendStreams(streams, midpointA, midpointB, mask);

            // ---- 骨骼权重扩展 ----
            if (!ConformalBoneWeights.TryRead(source, out var boneWeights, out var boneReadError))
            {
                Debug.LogWarning("[SPS Tug] 共形细分已跳过：读取骨骼权重失败（" + boneReadError + "）。");
                return source;
            }

            var extendedBones = boneWeights != null
                ? ConformalBoneWeights.BuildExtended(boneWeights, midpointA, midpointB)
                : null;

            ConformalBoneWeights.WritePayload bonePayload = null;
            if (extendedBones != null)
            {
                bonePayload = ConformalBoneWeights.PrepareWrite(newVertexCount, extendedBones, out var bonePrepareError);
                if (bonePayload == null)
                {
                    Debug.LogWarning("[SPS Tug] 共形细分已跳过：无法写回骨骼权重（" + bonePrepareError + "）。");
                    return source;
                }
            }

            try
            {
                // ---- 既有 BlendShape 帧缓存 + 线性扩展 ----
                if (!TryCaptureBlendShapeFrames(source, streams, newVertexCount, midpointA, midpointB, out var shapeFrames, out var shapeError))
                {
                    Debug.LogWarning("[SPS Tug] 共形细分已跳过：读取既有形态键失败（" + shapeError + "）。");
                    return source;
                }

                // ---- 结果合法性自检（绝不把 NaN 写进网格） ----
                if (!AreFinite(extended.Positions) || !AreFinite(extended.Normals))
                {
                    Debug.LogWarning("[SPS Tug] 共形细分已跳过：插值结果出现 NaN/Inf（请检查原始网格是否存在异常顶点）。");
                    return source;
                }

                // ---- 真正写回 ----
                ApplyToMesh(source, submeshCount, subTopologies, subIndices, finalTriangles, extended, shapeFrames, bonePayload);
            }
            finally
            {
                if (bonePayload != null) bonePayload.Dispose();
            }

            var finalRed = 0;
            var finalGreen = 0;
            for (var i = 0; i < finalTriangles.Count; i++)
            {
                if (finalTriangles[i].Kind == KindRed) finalRed++;
                else if (finalTriangles[i].Kind == KindGreen) finalGreen++;
            }

            Debug.Log("[SPS Tug] 共形细分完成：层数 " + levelsApplied + "/" + levels
                      + "，顶点 " + sourceVertexCount + " → " + newVertexCount
                      + "，三角形 " + originalTriangleCount + " → " + finalTriangles.Count
                      + "（红 " + finalRed + " / 绿缝合 " + finalGreen + "）"
                      + (nonTriangleSubmeshes > 0 ? "，另有 " + nonTriangleSubmeshes + " 个非三角形 submesh 保持原样" : ""));

            return source;
        }

        // ==================================================================
        // 红绿细分核心
        // ==================================================================

        private static List<Tri> RunLevels(
            List<Tri> initialTriangles,
            int sourceVertexCount,
            int levels,
            int blendShapeFrameCount,
            List<int> midpointA,
            List<int> midpointB,
            Dictionary<long, int> edgeMidpoints,
            out int levelsApplied,
            out string budgetMessage)
        {
            var current = initialTriangles;
            levelsApplied = 0;
            budgetMessage = null;

            // 局部函数：按 (min,max) 键获取或创建共享中点顶点。
            int GetOrCreateMidpoint(int i, int j)
            {
                var lo = i < j ? i : j;
                var hi = i < j ? j : i;
                var key = MakeEdgeKey(lo, hi);
                if (edgeMidpoints.TryGetValue(key, out var existing)) return existing;

                var index = sourceVertexCount + midpointA.Count;
                edgeMidpoints.Add(key, index);
                midpointA.Add(lo);
                midpointB.Add(hi);
                return index;
            }

            for (var level = 0; level < levels; level++)
            {
                var redCount = 0;
                for (var i = 0; i < current.Count; i++)
                {
                    if (current[i].Kind == KindRed) redCount++;
                }

                if (redCount == 0) break;

                // 预算保护：红色三角形每条边最多产生一个新顶点（3 * 红色数 是保守上界）。
                var projectedVertices = (long)sourceVertexCount + midpointA.Count + (long)redCount * 3L;
                if (!WithinBudget(projectedVertices, blendShapeFrameCount, out var reason))
                {
                    budgetMessage = reason;
                    break;
                }

                // 1) 标记所有红色三角形的三条边（中点全局共享，这是无裂缝的来源）。
                for (var i = 0; i < current.Count; i++)
                {
                    var tri = current[i];
                    if (tri.Kind != KindRed) continue;
                    GetOrCreateMidpoint(tri.A, tri.B);
                    GetOrCreateMidpoint(tri.B, tri.C);
                    GetOrCreateMidpoint(tri.C, tri.A);
                }

                // 2) 逐三角形重建：红色 1 拆 4；被波及 1~2 条的邻居 1 拆 2 / 1 拆 3 缝合。
                var next = new List<Tri>(current.Count + redCount * 3);
                for (var i = 0; i < current.Count; i++)
                {
                    var tri = current[i];
                    var childKind = tri.Kind == KindRed ? KindRed : KindGreen;

                    var hasAB = TryGetMidpoint(edgeMidpoints, tri.A, tri.B, out var mAB);
                    var hasBC = TryGetMidpoint(edgeMidpoints, tri.B, tri.C, out var mBC);
                    var hasCA = TryGetMidpoint(edgeMidpoints, tri.C, tri.A, out var mCA);

                    var splitCount = (hasAB ? 1 : 0) + (hasBC ? 1 : 0) + (hasCA ? 1 : 0);

                    switch (splitCount)
                    {
                        case 0:
                            // 完全未被波及：原样保留（红色三角形不可能走到这里）。
                            next.Add(tri);
                            break;

                        case 3:
                            // 红色 1 拆 4（严格保持原绕序）。
                            next.Add(new Tri { A = tri.A, B = mAB, C = mCA, Sub = tri.Sub, Kind = childKind });
                            next.Add(new Tri { A = tri.B, B = mBC, C = mAB, Sub = tri.Sub, Kind = childKind });
                            next.Add(new Tri { A = tri.C, B = mCA, C = mBC, Sub = tri.Sub, Kind = childKind });
                            next.Add(new Tri { A = mAB, B = mBC, C = mCA, Sub = tri.Sub, Kind = childKind });
                            break;

                        case 1:
                            // 绿色 1 拆 2：连接中点与对角顶点。
                            if (hasAB)
                            {
                                next.Add(new Tri { A = tri.A, B = mAB, C = tri.C, Sub = tri.Sub, Kind = childKind });
                                next.Add(new Tri { A = mAB, B = tri.B, C = tri.C, Sub = tri.Sub, Kind = childKind });
                            }
                            else if (hasBC)
                            {
                                next.Add(new Tri { A = tri.B, B = mBC, C = tri.A, Sub = tri.Sub, Kind = childKind });
                                next.Add(new Tri { A = mBC, B = tri.C, C = tri.A, Sub = tri.Sub, Kind = childKind });
                            }
                            else
                            {
                                next.Add(new Tri { A = tri.C, B = mCA, C = tri.B, Sub = tri.Sub, Kind = childKind });
                                next.Add(new Tri { A = mCA, B = tri.A, C = tri.B, Sub = tri.Sub, Kind = childKind });
                            }

                            break;

                        default:
                            // 绿色 1 拆 3：两条被分裂的边必共享一个顶点，以该顶点为角、
                            // 用「短对角线」（docs/05 §1.1 给出的对角线）把剩余四边形一拆为二。
                            if (hasAB && hasBC)
                            {
                                // 共享顶点 B
                                next.Add(new Tri { A = tri.B, B = mBC, C = mAB, Sub = tri.Sub, Kind = childKind });
                                next.Add(new Tri { A = tri.A, B = mAB, C = mBC, Sub = tri.Sub, Kind = childKind });
                                next.Add(new Tri { A = tri.A, B = mBC, C = tri.C, Sub = tri.Sub, Kind = childKind });
                            }
                            else if (hasBC && hasCA)
                            {
                                // 共享顶点 C
                                next.Add(new Tri { A = tri.C, B = mCA, C = mBC, Sub = tri.Sub, Kind = childKind });
                                next.Add(new Tri { A = tri.B, B = mBC, C = mCA, Sub = tri.Sub, Kind = childKind });
                                next.Add(new Tri { A = tri.B, B = mCA, C = tri.A, Sub = tri.Sub, Kind = childKind });
                            }
                            else
                            {
                                // 共享顶点 A
                                next.Add(new Tri { A = tri.A, B = mAB, C = mCA, Sub = tri.Sub, Kind = childKind });
                                next.Add(new Tri { A = tri.C, B = mCA, C = mAB, Sub = tri.Sub, Kind = childKind });
                                next.Add(new Tri { A = tri.C, B = mAB, C = tri.B, Sub = tri.Sub, Kind = childKind });
                            }

                            break;
                    }
                }

                current = next;
                levelsApplied++;
            }

            return current;
        }

        private static long MakeEdgeKey(int lo, int hi)
        {
            return ((long)lo << 32) | (uint)hi;
        }

        private static bool TryGetMidpoint(Dictionary<long, int> edgeMidpoints, int i, int j, out int midpoint)
        {
            var lo = i < j ? i : j;
            var hi = i < j ? j : i;
            return edgeMidpoints.TryGetValue(MakeEdgeKey(lo, hi), out midpoint);
        }

        private static bool WithinBudget(long projectedVertices, int blendShapeFrameCount, out string reason)
        {
            reason = null;

            if (projectedVertices > MaxVertexBudget)
            {
                reason = "细分后顶点数预计 " + projectedVertices + " 超过安全上限 " + MaxVertexBudget + "，为避免内存耗尽已停止";
                return false;
            }

            if (blendShapeFrameCount > 0)
            {
                var bytes = projectedVertices * (long)blendShapeFrameCount * 3L * 12L;
                if (bytes > MaxBlendShapeBytes)
                {
                    reason = "细分后需要保留的形态键数据约 " + (bytes / (1024L * 1024L)) + "MB 超过安全上限 "
                             + (MaxBlendShapeBytes / (1024L * 1024L)) + "MB，为避免内存耗尽已停止";
                    return false;
                }
            }

            return true;
        }

        // ==================================================================
        // 顶点流读取 / 扩展
        // ==================================================================

        private sealed class SourceStreams
        {
            public int VertexCount;
            public Vector3[] Positions;
            public Vector3[] Normals;
            public Vector4[] Tangents;
            public readonly List<Vector2>[] Uvs = new List<Vector2>[UvChannelCount];
            public readonly List<Vector4>[] Uv4s = new List<Vector4>[UvChannelCount];
            public readonly int[] UvDims = new int[UvChannelCount];
            public Color[] Colors;
            public Matrix4x4[] Bindposes;
        }

        private sealed class ExtendedStreams
        {
            public int VertexCount;
            public Vector3[] Positions;
            public Vector3[] Normals;
            public Vector4[] Tangents;
            public List<Vector2>[] Uvs;
            public List<Vector4>[] Uv4s;
            public int[] UvDims;
            public Color[] Colors;
            public Matrix4x4[] Bindposes;
        }

        private static bool TryReadStreams(Mesh mesh, out SourceStreams streams, out string error)
        {
            streams = null;
            error = null;

            var vertexCount = mesh.vertexCount;
            if (vertexCount <= 0)
            {
                error = "网格没有任何顶点";
                return false;
            }

            var result = new SourceStreams { VertexCount = vertexCount };

            try
            {
                result.Positions = mesh.vertices;
            }
            catch (Exception e)
            {
                error = "无法读取顶点位置（网格可能未勾选 Read/Write Enabled）：" + e.Message;
                return false;
            }

            if (result.Positions == null || result.Positions.Length != vertexCount)
            {
                error = "顶点位置数组长度与 vertexCount 不一致";
                return false;
            }

            try
            {
                var normals = mesh.normals;
                if (normals != null && normals.Length == vertexCount) result.Normals = normals;
            }
            catch (Exception)
            {
                result.Normals = null;
            }

            if (result.Normals == null)
            {
                error = "网格缺少法线（normal）通道，无法按契约插值法线";
                return false;
            }

            try
            {
                var tangents = mesh.tangents;
                if (tangents != null && tangents.Length == vertexCount) result.Tangents = tangents;
            }
            catch (Exception)
            {
                result.Tangents = null;
            }

            for (var channel = 0; channel < UvChannelCount; channel++)
            {
                try
                {
                    var attr = VertexAttribute.TexCoord0 + channel;
                    var dim = mesh.HasVertexAttribute(attr) ? mesh.GetVertexAttributeDimension(attr) : 0;
                    if (dim <= 0 && channel == 0) dim = 2;
                    if (dim <= 0) continue;

                    if (dim > 2)
                    {
                        var list4 = new List<Vector4>(vertexCount);
                        mesh.GetUVs(channel, list4);
                        if (list4.Count == vertexCount)
                        {
                            result.Uv4s[channel] = list4;
                            result.UvDims[channel] = dim;
                            if (channel == 0)
                            {
                                var uv0List = new List<Vector2>(vertexCount);
                                for (var i = 0; i < vertexCount; i++) uv0List.Add(new Vector2(list4[i].x, list4[i].y));
                                result.Uvs[0] = uv0List;
                            }
                            continue;
                        }
                    }

                    var list = new List<Vector2>(vertexCount);
                    mesh.GetUVs(channel, list);
                    if (list.Count == vertexCount)
                    {
                        result.Uvs[channel] = list;
                        result.UvDims[channel] = 2;
                    }
                }
                catch (Exception)
                {
                    // 该通道不存在，按「不存在」处理。
                }
            }

            if (result.Uvs[0] == null)
            {
                error = "网格缺少 UV0 通道，无法按遮罩分类三角形";
                return false;
            }

            try
            {
                var colors = mesh.colors;
                if (colors != null && colors.Length == vertexCount) result.Colors = colors;
            }
            catch (Exception)
            {
                result.Colors = null;
            }

            try
            {
                var bp = mesh.bindposes;
                if (bp != null && bp.Length > 0) result.Bindposes = bp;
            }
            catch (Exception)
            {
                result.Bindposes = null;
            }

            streams = result;
            return true;
        }

        private static ExtendedStreams ExtendStreams(
            SourceStreams source,
            List<int> midpointA,
            List<int> midpointB,
            SpsTugMask mask)
        {
            var sourceVertexCount = source.VertexCount;
            var added = midpointA.Count;
            var vertexCount = sourceVertexCount + added;

            var result = new ExtendedStreams
            {
                VertexCount = vertexCount,
                Uvs = new List<Vector2>[UvChannelCount],
                Uv4s = new List<Vector4>[UvChannelCount],
                UvDims = new int[UvChannelCount],
                Bindposes = source.Bindposes
            };

            // ---- UV 通道先行：位置的 Phong 圆润需要在中点 UV 处采样遮罩（同时保真 2D/3D/4D UV 维度） ----
            for (var channel = 0; channel < UvChannelCount; channel++)
            {
                result.UvDims[channel] = source.UvDims[channel];
                if (source.Uv4s[channel] != null)
                {
                    var extended4 = new List<Vector4>(vertexCount);
                    extended4.AddRange(source.Uv4s[channel]);
                    result.Uv4s[channel] = extended4;
                }
                if (source.Uvs[channel] != null)
                {
                    var extendedChannel = new List<Vector2>(vertexCount);
                    extendedChannel.AddRange(source.Uvs[channel]);
                    result.Uvs[channel] = extendedChannel;
                }
            }

            for (var m = 0; m < added; m++)
            {
                var a = midpointA[m];
                var b = midpointB[m];
                for (var channel = 0; channel < UvChannelCount; channel++)
                {
                    var extended4 = result.Uv4s[channel];
                    if (extended4 != null)
                    {
                        var ua4 = source.Uv4s[channel][a];
                        var ub4 = source.Uv4s[channel][b];
                        extended4.Add(0.5f * (ua4 + ub4));
                    }

                    var extendedChannel = result.Uvs[channel];
                    if (extendedChannel != null)
                    {
                        var ua = source.Uvs[channel][a];
                        var ub = source.Uvs[channel][b];
                        extendedChannel.Add(new Vector2(0.5f * (ua.x + ub.x), 0.5f * (ua.y + ub.y)));
                    }
                }
            }

            // ---- 位置（线性中点 + 可选 Phong 圆润） ----
            result.Positions = new Vector3[vertexCount];
            Array.Copy(source.Positions, 0, result.Positions, 0, sourceVertexCount);

            for (var m = 0; m < added; m++)
            {
                var a = midpointA[m];
                var b = midpointB[m];
                var pa = source.Positions[a];
                var pb = source.Positions[b];
                var linear = 0.5f * (pa + pb);

                var position = linear;
                var uvMid = result.Uvs[0][sourceVertexCount + m];
                if (mask.SampleTessBand(uvMid.x, uvMid.y) > TessActiveThreshold)
                {
                    position = PhongMidpoint(pa, pb, source.Normals[a], source.Normals[b], linear);
                }

                if (!IsFinite(position)) position = linear;
                if (!IsFinite(position)) position = pa;
                result.Positions[sourceVertexCount + m] = position;
            }

            // ---- 法线（归一化平均） ----
            result.Normals = new Vector3[vertexCount];
            Array.Copy(source.Normals, 0, result.Normals, 0, sourceVertexCount);

            for (var m = 0; m < added; m++)
            {
                var a = midpointA[m];
                var b = midpointB[m];
                var normal = source.Normals[a] + source.Normals[b];
                if (normal.sqrMagnitude > 1e-12f) normal.Normalize();
                else normal = source.Normals[a].sqrMagnitude > 1e-12f ? source.Normals[a].normalized : Vector3.up;
                if (!IsFinite(normal)) normal = Vector3.up;
                result.Normals[sourceVertexCount + m] = normal;
            }

            // ---- 切线（插值 xyz → 对新法线做 Gram-Schmidt 正交化 → 保留 w） ----
            if (source.Tangents != null)
            {
                result.Tangents = new Vector4[vertexCount];
                Array.Copy(source.Tangents, 0, result.Tangents, 0, sourceVertexCount);

                for (var m = 0; m < added; m++)
                {
                    var a = midpointA[m];
                    var b = midpointB[m];
                    var ta = source.Tangents[a];
                    var tb = source.Tangents[b];
                    var normal = result.Normals[sourceVertexCount + m];

                    var tangent = new Vector3(
                        0.5f * (ta.x + tb.x),
                        0.5f * (ta.y + tb.y),
                        0.5f * (ta.z + tb.z));

                    tangent -= Vector3.Dot(tangent, normal) * normal;
                    if (tangent.sqrMagnitude < 1e-10f)
                    {
                        var axis = Mathf.Abs(normal.x) < 0.9f ? Vector3.right : Vector3.up;
                        tangent = Vector3.Cross(normal, axis);
                    }

                    if (tangent.sqrMagnitude < 1e-10f) tangent = Vector3.right;
                    tangent.Normalize();
                    if (!IsFinite(tangent)) tangent = Vector3.right;

                    // w 分量是副切线符号，直接沿用起点端点（两端通常一致）。
                    result.Tangents[sourceVertexCount + m] = new Vector4(tangent.x, tangent.y, tangent.z, ta.w);
                }
            }

            // ---- 顶点色 ----
            if (source.Colors != null)
            {
                result.Colors = new Color[vertexCount];
                Array.Copy(source.Colors, 0, result.Colors, 0, sourceVertexCount);

                for (var m = 0; m < added; m++)
                {
                    var a = midpointA[m];
                    var b = midpointB[m];
                    var ca = source.Colors[a];
                    var cb = source.Colors[b];
                    result.Colors[sourceVertexCount + m] = new Color(
                        0.5f * (ca.r + cb.r),
                        0.5f * (ca.g + cb.g),
                        0.5f * (ca.b + cb.b),
                        0.5f * (ca.a + cb.a));
                }
            }

            return result;
        }

        /// <summary>
        /// Phong 圆润中点：分别把线性中点投影到两端的切平面，取平均后再与线性中点混合一个小比例。
        /// </summary>
        private static Vector3 PhongMidpoint(Vector3 pa, Vector3 pb, Vector3 na, Vector3 nb, Vector3 linear)
        {
            var hasA = na.sqrMagnitude > 1e-12f;
            var hasB = nb.sqrMagnitude > 1e-12f;
            if (!hasA && !hasB) return linear;

            var projectedA = linear;
            if (hasA)
            {
                var normalA = na.normalized;
                projectedA = linear - Vector3.Dot(linear - pa, normalA) * normalA;
            }

            var projectedB = linear;
            if (hasB)
            {
                var normalB = nb.normalized;
                projectedB = linear - Vector3.Dot(linear - pb, normalB) * normalB;
            }

            var rounded = 0.5f * (projectedA + projectedB);
            var blended = Vector3.LerpUnclamped(linear, rounded, PhongRoundingBlend);
            return IsFinite(blended) ? blended : linear;
        }

        // ==================================================================
        // 既有 BlendShape 帧缓存 + 线性扩展
        // ==================================================================

        private sealed class ShapeFrame
        {
            public string Name;
            public float Weight;
            public Vector3[] DeltaVertices;
            public Vector3[] DeltaNormals;
            public Vector3[] DeltaTangents;
        }

        private static bool TryCaptureBlendShapeFrames(
            Mesh mesh,
            SourceStreams streams,
            int newVertexCount,
            List<int> midpointA,
            List<int> midpointB,
            out List<ShapeFrame> frames,
            out string error)
        {
            frames = new List<ShapeFrame>();
            error = null;

            var shapeCount = mesh.blendShapeCount;
            if (shapeCount == 0) return true;

            var sourceVertexCount = streams.VertexCount;
            var added = midpointA.Count;
            var duplicateNames = new HashSet<string>(StringComparer.Ordinal);
            var warnedDuplicate = false;
            var sourceHasTangents = streams.Tangents != null;

            // 读取用的临时数组按源顶点数精确分配（Unity 要求数组长度与 vertexCount 匹配）。
            var sourceVertices = new Vector3[sourceVertexCount];
            var sourceNormals = new Vector3[sourceVertexCount];
            var sourceTangents = new Vector3[sourceVertexCount];

            for (var shape = 0; shape < shapeCount; shape++)
            {
                var name = mesh.GetBlendShapeName(shape);
                var frameCount = mesh.GetBlendShapeFrameCount(shape);

                if (frameCount <= 0)
                {
                    Debug.LogWarning("[SPS Tug] 形态键 \"" + name + "\" 没有任何帧，细分后无法重建（Unity 不允许创建零帧形态键），已跳过。");
                    continue;
                }

                if (!duplicateNames.Add(name) && !warnedDuplicate)
                {
                    warnedDuplicate = true;
                    Debug.LogWarning("[SPS Tug] 网格存在重名形态键（例如 \"" + name + "\"）。Unity 的形态键按名字寻址，重建后这些同名帧会被合并为一个形态键。");
                }

                for (var frame = 0; frame < frameCount; frame++)
                {
                    var frameWeight = mesh.GetBlendShapeFrameWeight(shape, frame);
                    try
                    {
                        mesh.GetBlendShapeFrameVertices(shape, frame, sourceVertices, sourceNormals, sourceTangents);
                    }
                    catch (Exception e)
                    {
                        error = "读取形态键 \"" + name + "\" 第 " + frame + " 帧失败：" + e.Message;
                        return false;
                    }

                    var deltaVertices = new Vector3[newVertexCount];
                    Array.Copy(sourceVertices, 0, deltaVertices, 0, sourceVertexCount);
                    for (var m = 0; m < added; m++)
                    {
                        deltaVertices[sourceVertexCount + m] = 0.5f * (sourceVertices[midpointA[m]] + sourceVertices[midpointB[m]]);
                    }

                    var deltaNormals = new Vector3[newVertexCount];
                    Array.Copy(sourceNormals, 0, deltaNormals, 0, sourceVertexCount);
                    for (var m = 0; m < added; m++)
                    {
                        deltaNormals[sourceVertexCount + m] = 0.5f * (sourceNormals[midpointA[m]] + sourceNormals[midpointB[m]]);
                    }

                    // 原网格没有切线流时，形态键的切线增量无意义 → 保持 null（与源数据语义一致）。
                    Vector3[] deltaTangents = null;
                    if (sourceHasTangents)
                    {
                        deltaTangents = new Vector3[newVertexCount];
                        Array.Copy(sourceTangents, 0, deltaTangents, 0, sourceVertexCount);
                        for (var m = 0; m < added; m++)
                        {
                            deltaTangents[sourceVertexCount + m] = 0.5f * (sourceTangents[midpointA[m]] + sourceTangents[midpointB[m]]);
                        }

                        // 全零切线增量等价于 null，省下 1/3 形态键内存。
                        if (IsAllZero(deltaTangents)) deltaTangents = null;
                    }

                    frames.Add(new ShapeFrame
                    {
                        Name = name,
                        Weight = frameWeight,
                        DeltaVertices = deltaVertices,
                        DeltaNormals = deltaNormals,
                        DeltaTangents = deltaTangents
                    });
                }
            }

            return true;
        }

        // ==================================================================
        // 写回网格
        // ==================================================================

        private static void ApplyToMesh(
            Mesh mesh,
            int submeshCount,
            MeshTopology[] topologies,
            int[][] originalIndices,
            List<Tri> triangles,
            ExtendedStreams data,
            List<ShapeFrame> shapeFrames,
            ConformalBoneWeights.WritePayload bonePayload)
        {
            var vertexCount = data.VertexCount;

            // 每个 submesh 独立的细分三角形列表（绝不合并 submesh）。
            var perSubmesh = new int[submeshCount][];
            var buffers = new List<int>[submeshCount];
            for (var sub = 0; sub < submeshCount; sub++) buffers[sub] = new List<int>();

            for (var i = 0; i < triangles.Count; i++)
            {
                var tri = triangles[i];
                if (tri.Sub < 0 || tri.Sub >= submeshCount) continue;
                var buffer = buffers[tri.Sub];
                buffer.Add(tri.A);
                buffer.Add(tri.B);
                buffer.Add(tri.C);
            }

            for (var sub = 0; sub < submeshCount; sub++)
            {
                if (topologies[sub] == MeshTopology.Triangles)
                {
                    perSubmesh[sub] = buffers[sub].ToArray();
                }
                else
                {
                    // 非三角形拓扑（Lines / Points / Quads）不参与细分，原样保留但把索引夹到合法范围。
                    var original = originalIndices[sub];
                    var sanitized = new int[original.Length];
                    for (var i = 0; i < original.Length; i++)
                    {
                        sanitized[i] = original[i] < 0 ? 0 : (original[i] >= vertexCount ? vertexCount - 1 : original[i]);
                    }

                    perSubmesh[sub] = sanitized;
                }
            }

            // 1) 彻底清空旧顶点缓冲布局与属性流（防止第三方插件生成的压缩/多流/自定义步长 Mesh 在扩容后产生 vertex stride 不一致）。
            mesh.Clear(false);

            // 2) 索引格式：顶点数 > 65535 必须 UInt32，否则 UInt16（必须在写顶点/索引之前设置）。
            mesh.indexFormat = vertexCount > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;

            // 3) 写入标准连续顶点流。
            mesh.SetVertices(data.Positions);
            if (data.Normals != null) mesh.SetNormals(data.Normals);
            if (data.Tangents != null) mesh.SetTangents(data.Tangents);
            for (var channel = 0; channel < UvChannelCount; channel++)
            {
                if (data.Uv4s != null && data.Uv4s[channel] != null)
                {
                    if (data.UvDims[channel] == 3)
                    {
                        var list3 = new List<Vector3>(vertexCount);
                        var src4 = data.Uv4s[channel];
                        for (var i = 0; i < src4.Count; i++) list3.Add(new Vector3(src4[i].x, src4[i].y, src4[i].z));
                        mesh.SetUVs(channel, list3);
                    }
                    else
                    {
                        mesh.SetUVs(channel, data.Uv4s[channel]);
                    }
                }
                else if (data.Uvs[channel] != null)
                {
                    mesh.SetUVs(channel, data.Uvs[channel]);
                }
            }

            if (data.Colors != null) mesh.SetColors(data.Colors);

            // 4) 逐 submesh 写回索引（保持原 submesh 数量与拓扑类型）。
            mesh.subMeshCount = submeshCount;
            for (var sub = 0; sub < submeshCount; sub++)
            {
                mesh.SetIndices(perSubmesh[sub], topologies[sub], sub, false);
            }

            // 5) 恢复 bindposes 并写回骨骼权重（必须在 SetVertices 之后）。
            if (data.Bindposes != null && data.Bindposes.Length > 0)
            {
                mesh.bindposes = data.Bindposes;
            }

            if (bonePayload != null)
            {
                if (!ConformalBoneWeights.Apply(mesh, bonePayload, out var boneApplyError))
                {
                    throw new InvalidOperationException("写回骨骼权重失败：" + boneApplyError);
                }
            }

            // 6) 重建既有形态键。
            for (var i = 0; i < shapeFrames.Count; i++)
            {
                var frame = shapeFrames[i];
                mesh.AddBlendShapeFrame(frame.Name, frame.Weight, frame.DeltaVertices, frame.DeltaNormals, frame.DeltaTangents);
            }

            mesh.RecalculateBounds();
            mesh.UploadMeshData(false);
        }

        // ==================================================================
        // 自检：水密性 / 索引合法性
        // ==================================================================

        /// <summary>
        /// 水密性自检（集成冒烟测试使用）：
        ///  (a) 所有索引都在 [0, vertexCount) 内；
        ///  (b) 每个顶点至少被使用一次；
        ///  (c) 每条无向边（忽略方向）在整张网格中恰好出现 2 次——即不存在 T 型顶点/裂缝。
        ///
        /// 注意：开放曲面（例如带了眼睛/嘴部开孔的 Body 网格）本身存在只出现 1 次的「边界边」，
        /// 此时本方法会返回 false，并在 error 中单独报告边界边数量；
        /// 对开放曲面请使用 <see cref="ValidateWatertight(Mesh,bool,out string)"/> 并传 allowBoundaryEdges = true。
        /// </summary>
        internal static bool ValidateWatertight(Mesh mesh, out string error)
        {
            return ValidateWatertight(mesh, false, out error);
        }

        /// <summary>
        /// 水密性自检（可选允许开放边界）。
        /// <paramref name="allowBoundaryEdges"/> 为 true 时，只被 1 个三角形使用的「边界边」视为合法，
        /// 但仍然要求：索引合法、没有未使用顶点、没有非流形边（被 &gt;2 个三角形共享）。
        /// 这对「本该开放」的网格（例如 plane / 带开口的衣服）验证无 T 型裂缝更有意义。
        /// </summary>
        internal static bool ValidateWatertight(Mesh mesh, bool allowBoundaryEdges, out string error)
        {
            error = null;

            if (mesh == null)
            {
                error = "网格为 null";
                return false;
            }

            var vertexCount = mesh.vertexCount;
            if (vertexCount <= 0)
            {
                error = "网格没有任何顶点";
                return false;
            }

            var submeshCount = mesh.subMeshCount;
            var used = new bool[vertexCount];
            var edgeCounts = new Dictionary<long, int>(Mathf.Max(64, vertexCount * 2));

            var triangleCount = 0;
            var badIndexCount = 0;
            var badIndexSample = string.Empty;

            // 第一遍：标记被使用的顶点（包括非三角形拓扑）。
            for (var sub = 0; sub < submeshCount; sub++)
            {
                var indices = mesh.GetIndices(sub);
                if (indices == null) continue;
                for (var i = 0; i < indices.Length; i++)
                {
                    var index = indices[i];
                    if (index < 0 || index >= vertexCount) continue;
                    used[index] = true;
                }
            }

            // 第二遍：三角形拓扑的索引/边检查。
            for (var sub = 0; sub < submeshCount; sub++)
            {
                if (mesh.GetTopology(sub) != MeshTopology.Triangles) continue;

                var indices = mesh.GetIndices(sub);
                if (indices == null) continue;

                for (var i = 0; i + 2 < indices.Length; i += 3)
                {
                    var a = indices[i];
                    var b = indices[i + 1];
                    var c = indices[i + 2];

                    if (a < 0 || b < 0 || c < 0 || a >= vertexCount || b >= vertexCount || c >= vertexCount)
                    {
                        badIndexCount++;
                        if (badIndexSample.Length == 0) badIndexSample = "submesh " + sub + " 三角形 " + (i / 3) + " = (" + a + ", " + b + ", " + c + ")";
                        continue;
                    }

                    triangleCount++;
                    AddEdge(edgeCounts, a, b);
                    AddEdge(edgeCounts, b, c);
                    AddEdge(edgeCounts, c, a);
                }
            }

            var unusedCount = 0;
            for (var i = 0; i < vertexCount; i++)
            {
                if (!used[i]) unusedCount++;
            }

            var boundaryEdges = 0;
            var nonManifoldEdges = 0;
            foreach (var pair in edgeCounts)
            {
                if (pair.Value == 1) boundaryEdges++;
                else if (pair.Value > 2) nonManifoldEdges++;
            }

            Debug.Log("[SPS Tug] 水密性自检：顶点=" + vertexCount
                      + "，三角形=" + triangleCount
                      + "，无向边=" + edgeCounts.Count
                      + "，未使用顶点=" + unusedCount
                      + "，边界边(仅 1 次)=" + boundaryEdges
                      + "，非流形边(>2 次)=" + nonManifoldEdges
                      + "，越界索引=" + badIndexCount);

            if (badIndexCount > 0)
            {
                error = "存在 " + badIndexCount + " 个索引越界的三角形，例如 " + badIndexSample;
                return false;
            }

            if (unusedCount > 0)
            {
                error = "存在 " + unusedCount + " 个从未被任何三角形（或其它拓扑）使用的顶点";
                return false;
            }

            if (nonManifoldEdges > 0)
            {
                error = "存在 " + nonManifoldEdges + " 条非流形边（被超过 2 个三角形共享）";
                return false;
            }

            if (boundaryEdges > 0 && !allowBoundaryEdges)
            {
                error = "网格不是闭合流形：存在 " + boundaryEdges + " 条只被 1 个三角形使用的边界边（开放曲面会正常出现这种情况；可改用 allowBoundaryEdges = true 的自检重载）";
                return false;
            }

            return true;
        }

        private static void AddEdge(Dictionary<long, int> edgeCounts, int i, int j)
        {
            var lo = i < j ? i : j;
            var hi = i < j ? j : i;
            var key = MakeEdgeKey(lo, hi);
            edgeCounts.TryGetValue(key, out var count);
            edgeCounts[key] = count + 1;
        }

        // ==================================================================
        // 小工具
        // ==================================================================

        private static bool IsFinite(Vector3 value)
        {
            return !float.IsNaN(value.x) && !float.IsInfinity(value.x)
                   && !float.IsNaN(value.y) && !float.IsInfinity(value.y)
                   && !float.IsNaN(value.z) && !float.IsInfinity(value.z);
        }

        private static bool AreFinite(Vector3[] values)
        {
            if (values == null) return true;
            for (var i = 0; i < values.Length; i++)
            {
                if (!IsFinite(values[i])) return false;
            }

            return true;
        }

        private static bool IsAllZero(Vector3[] values)
        {
            if (values == null) return true;
            for (var i = 0; i < values.Length; i++)
            {
                if (values[i].sqrMagnitude > 1e-20f) return false;
            }

            return true;
        }
    }
}
