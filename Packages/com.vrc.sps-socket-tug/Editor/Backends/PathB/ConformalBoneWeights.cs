using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

namespace Vrc.SpsSocketTug.Editor.Backends.PathB
{
    /// <summary>
    /// 共形细分的骨骼权重扩展与写回。
    ///
    /// 契约（INTERNAL_CONTRACT）要求支持任意数量骨骼流，因此使用
    /// <c>Mesh.GetBonesPerVertex()</c> / <c>Mesh.GetAllBoneWeights()</c> / <c>Mesh.SetBoneWeights()</c>，
    /// 而不是只支持 4 影响的 <c>mesh.boneWeights</c>。
    ///
    ///  · 读取：Contract 无骨骼流时返回 table = null（正常情况，调用方跳过写回）；
    ///  · 扩展：每个新中点把两端点的 (boneIndex, weight*0.5) 合并求和 → 取前 4 → 归一化到精确 1；
    ///  · 写回：先在修改网格之前用 Allocator.Temp 预分配 NativeArray 并填好，
    ///    失败则直接放弃细分（不会把网格改坏），成功后在 finally 中释放。
    /// </summary>
    internal static class ConformalBoneWeights
    {
        /// <summary>新生成的中点顶点最多保留的骨骼影响数（契约要求 top 4）。</summary>
        internal const int MaxInfluencesPerNewVertex = 4;

        /// <summary>紧凑的「每顶点骨骼影响区间」表（偏移量 + 索引 + 权重）。</summary>
        internal sealed class WeightTable
        {
            public int VertexCount;
            public int[] Offsets;      // 长度 VertexCount + 1
            public int[] BoneIndices;  // 长度 = Offsets[VertexCount]
            public float[] Weights;

            public int InfluenceCount(int vertex)
            {
                if (Offsets == null || vertex < 0 || vertex + 1 >= Offsets.Length) return 0;
                return Offsets[vertex + 1] - Offsets[vertex];
            }
        }

        /// <summary>写回载荷：两个 Allocator.Temp 的 NativeArray，必须在同一帧内 Dispose。</summary>
        internal sealed class WritePayload : IDisposable
        {
            internal NativeArray<byte> BonesPerVertex;
            internal NativeArray<BoneWeight1> Weights;
            private bool _disposed;

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                if (BonesPerVertex.IsCreated) BonesPerVertex.Dispose();
                if (Weights.IsCreated) Weights.Dispose();
            }
        }

        // ------------------------------------------------------------------
        // 读取
        // ------------------------------------------------------------------

        /// <summary>
        /// 读取网格的骨骼权重。返回 true 表示流程成功（table 为 null 表示网格本来就没有蒙皮权重）。
        /// </summary>
        public static bool TryRead(Mesh mesh, out WeightTable table, out string error)
        {
            table = null;
            error = null;

            if (mesh == null)
            {
                error = "网格为 null";
                return false;
            }

            try
            {
                var vertexCount = mesh.vertexCount;
                if (vertexCount <= 0)
                {
                    error = "网格没有任何顶点";
                    return false;
                }

                // 这两个 NativeArray 由 Mesh 内部持有，绝不能 Dispose。
                var bonesPerVertex = mesh.GetBonesPerVertex();
                var allWeights = mesh.GetAllBoneWeights();

                if (!bonesPerVertex.IsCreated || bonesPerVertex.Length == 0)
                {
                    // 网格没有骨骼权重通道：属于正常情况（例如程序化网格）。
                    return true;
                }

                if (bonesPerVertex.Length != vertexCount)
                {
                    error = $"GetBonesPerVertex 长度（{bonesPerVertex.Length}）与顶点数（{vertexCount}）不一致";
                    return false;
                }

                var offsets = new int[vertexCount + 1];
                var boneIndices = new List<int>(allWeights.Length);
                var weights = new List<float>(allWeights.Length);

                var cursor = 0;
                var anyWeight = false;
                for (var i = 0; i < vertexCount; i++)
                {
                    offsets[i] = cursor;
                    int influenceCount = bonesPerVertex[i];
                    for (var k = 0; k < influenceCount; k++)
                    {
                        if (cursor >= allWeights.Length)
                        {
                            error = "GetAllBoneWeights 数据长度不足，网格骨骼权重数据不一致";
                            return false;
                        }

                        var boneWeight = allWeights[cursor];
                        var weight = boneWeight.weight;
                        if (float.IsNaN(weight) || float.IsInfinity(weight) || weight < 0f) weight = 0f;
                        if (weight > 1f) weight = 1f;

                        boneIndices.Add(boneWeight.boneIndex);
                        weights.Add(weight);
                        if (weight > 0f) anyWeight = true;
                        cursor++;
                    }
                }

                offsets[vertexCount] = cursor;

                if (!anyWeight) return true; // 全为零权重：视为没有蒙皮

                table = new WeightTable
                {
                    VertexCount = vertexCount,
                    Offsets = offsets,
                    BoneIndices = boneIndices.ToArray(),
                    Weights = weights.ToArray()
                };
                return true;
            }
            catch (Exception e)
            {
                error = "读取骨骼权重失败：" + e.Message;
                return false;
            }
        }

        // ------------------------------------------------------------------
        // 扩展（为新中点插值权重）
        // ------------------------------------------------------------------

        /// <summary>
        /// 在原权重表基础上，为每个新中点（来自边 midA[m] → midB[m]）追加合并后的影响。
        /// 原顶点保持原样（不重排、不重新归一化，避免语义漂移）。
        /// </summary>
        public static WeightTable BuildExtended(WeightTable source, IList<int> midA, IList<int> midB)
        {
            if (source == null) return null;
            if (midA == null || midB == null || midA.Count != midB.Count) return null;

            var addedCount = midA.Count;
            var sourceVertexCount = source.VertexCount;
            var vertexCount = sourceVertexCount + addedCount;

            var boneIndices = new List<int>(source.BoneIndices.Length + addedCount * 2);
            var weights = new List<float>(source.Weights.Length + addedCount * 2);
            var offsets = new int[vertexCount + 1];

            for (var i = 0; i < sourceVertexCount; i++)
            {
                offsets[i] = boneIndices.Count;
                var start = source.Offsets[i];
                var end = source.Offsets[i + 1];
                for (var k = start; k < end; k++)
                {
                    boneIndices.Add(source.BoneIndices[k]);
                    weights.Add(source.Weights[k]);
                }
            }

            var mergeBones = new int[64];
            var mergeWeights = new float[64];
            for (var m = 0; m < addedCount; m++)
            {
                var vertex = sourceVertexCount + m;
                offsets[vertex] = boneIndices.Count;
                var count = MergeMidpoint(source, midA[m], midB[m], mergeBones, mergeWeights);
                for (var k = 0; k < count; k++)
                {
                    boneIndices.Add(mergeBones[k]);
                    weights.Add(mergeWeights[k]);
                }
            }

            offsets[vertexCount] = boneIndices.Count;

            return new WeightTable
            {
                VertexCount = vertexCount,
                Offsets = offsets,
                BoneIndices = boneIndices.ToArray(),
                Weights = weights.ToArray()
            };
        }

        /// <summary>
        /// 合并边两端点的权重（各乘 0.5），同骨骼求和，取权重最大的前 4 个，并归一化到精确 1。
        /// 返回写入缓冲区的数量。
        /// </summary>
        private static int MergeMidpoint(WeightTable source, int a, int b, int[] boneBuffer, float[] weightBuffer)
        {
            var count = 0;
            for (var pass = 0; pass < 2; pass++)
            {
                var vertex = pass == 0 ? a : b;
                if (vertex < 0 || vertex >= source.VertexCount) continue;

                var start = source.Offsets[vertex];
                var end = source.Offsets[vertex + 1];
                for (var k = start; k < end; k++)
                {
                    var bone = source.BoneIndices[k];
                    var weight = source.Weights[k] * 0.5f;
                    if (bone < 0 || weight <= 0f) continue;

                    var found = -1;
                    for (var i = 0; i < count; i++)
                    {
                        if (boneBuffer[i] == bone)
                        {
                            found = i;
                            break;
                        }
                    }

                    if (found >= 0)
                    {
                        weightBuffer[found] += weight;
                    }
                    else if (count < boneBuffer.Length)
                    {
                        boneBuffer[count] = bone;
                        weightBuffer[count] = weight;
                        count++;
                    }
                }
            }

            if (count == 0) return 0;

            // 取权重最大的前 MaxInfluencesPerNewVertex 个（部分选择排序，count 很小）。
            var keep = Mathf.Min(count, MaxInfluencesPerNewVertex);
            for (var i = 0; i < keep; i++)
            {
                var best = i;
                for (var j = i + 1; j < count; j++)
                {
                    if (weightBuffer[j] > weightBuffer[best]) best = j;
                }

                if (best == i) continue;

                var swapBone = boneBuffer[i];
                boneBuffer[i] = boneBuffer[best];
                boneBuffer[best] = swapBone;
                var swapWeight = weightBuffer[i];
                weightBuffer[i] = weightBuffer[best];
                weightBuffer[best] = swapWeight;
            }

            count = keep;

            var sum = 0f;
            for (var i = 0; i < count; i++) sum += weightBuffer[i];
            if (sum <= 1e-8f) return 0;

            var inv = 1f / sum;
            var accumulated = 0f;
            for (var i = 0; i < count - 1; i++)
            {
                weightBuffer[i] = Mathf.Clamp01(weightBuffer[i] * inv);
                accumulated += weightBuffer[i];
            }

            // 用最后一根骨骼补齐，保证权重和精确等于 1。
            weightBuffer[count - 1] = Mathf.Clamp01(1f - accumulated);
            return count;
        }

        // ------------------------------------------------------------------
        // 写回
        // ------------------------------------------------------------------

        /// <summary>
        /// 在真正修改网格之前预先构造并填充 NativeArray，失败时安全放弃、不弄坏网格。
        /// </summary>
        public static WritePayload PrepareWrite(int expectedVertexCount, WeightTable table, out string error)
        {
            error = null;
            if (table == null) return null;

            if (table.VertexCount != expectedVertexCount)
            {
                error = $"骨骼权重表顶点数（{table.VertexCount}）与细分后顶点数（{expectedVertexCount}）不一致";
                return null;
            }

            for (var i = 0; i < expectedVertexCount; i++)
            {
                if (table.InfluenceCount(i) > 255)
                {
                    error = "单个顶点的骨骼影响数超过 255，Unity 无法写回";
                    return null;
                }
            }

            var total = table.Offsets[expectedVertexCount];
            if (total < 0 || total > 64 * 1024 * 1024)
            {
                error = $"骨骼权重总影响数异常（{total}）";
                return null;
            }

            NativeArray<byte> bonesPerVertex = default;
            NativeArray<BoneWeight1> weights = default;
            try
            {
                bonesPerVertex = new NativeArray<byte>(expectedVertexCount, Allocator.Temp, NativeArrayOptions.ClearMemory);
                weights = new NativeArray<BoneWeight1>(total, Allocator.Temp, NativeArrayOptions.ClearMemory);

                for (var i = 0; i < expectedVertexCount; i++)
                {
                    bonesPerVertex[i] = (byte)table.InfluenceCount(i);
                }

                var cursor = 0;
                for (var i = 0; i < expectedVertexCount; i++)
                {
                    var start = table.Offsets[i];
                    var end = table.Offsets[i + 1];
                    for (var k = start; k < end; k++)
                    {
                        weights[cursor] = new BoneWeight1
                        {
                            boneIndex = table.BoneIndices[k],
                            weight = Mathf.Clamp01(table.Weights[k])
                        };
                        cursor++;
                    }
                }

                if (cursor != total) throw new InvalidOperationException("骨骼权重数量与偏移表不一致");

                return new WritePayload { BonesPerVertex = bonesPerVertex, Weights = weights };
            }
            catch (Exception e)
            {
                if (bonesPerVertex.IsCreated) bonesPerVertex.Dispose();
                if (weights.IsCreated) weights.Dispose();
                error = "构造骨骼权重 NativeArray 失败：" + e.Message;
                return null;
            }
        }

        /// <summary>把预先构造好的骨骼权重写入网格（必须在 SetVertices 之后调用）。</summary>
        public static bool Apply(Mesh mesh, WritePayload payload, out string error)
        {
            error = null;
            if (payload == null) return true;

            try
            {
                mesh.SetBoneWeights(payload.BonesPerVertex, payload.Weights);
                return true;
            }
            catch (Exception e)
            {
                error = "写回骨骼权重失败：" + e.Message;
                return false;
            }
        }
    }
}
