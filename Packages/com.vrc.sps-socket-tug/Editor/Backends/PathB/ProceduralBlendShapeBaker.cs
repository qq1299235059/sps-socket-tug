using System;
using System.Collections.Generic;
using UnityEngine;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.Backends.PathB
{
    /// <summary>
    /// 多阶非线性形态键烘焙器。
    /// 复用与 HLSL 完全相同的悬链线牵引公式，把拔出过程采样成 4 帧形态键；
    /// 严格保留模型原始顶点法线（deltaNormals = null），避免破坏二次元角色脸部手工平滑法线导致奇怪阴影。
    /// </summary>
    internal static class ProceduralBlendShapeBaker
    {
        private static readonly float[] FrameWeights = { 25f, 50f, 75f, 100f };

        /// <summary>
        /// 在网格上烘焙 <paramref name="pullShapeName"/>（4 帧）与 <paramref name="pushInShapeName"/>（1 帧）。
        /// 网格必须是可写克隆，且顶点数与三角形索引保持有效。
        /// </summary>
        public static void Bake(
            Mesh mesh,
            SpsTugInstance inst,
            int[] triangleFilter,
            string pullShapeName,
            string pushInShapeName)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));

            var vertexCount = mesh.vertexCount;
            var vertices = mesh.vertices;
            var uvs = mesh.uv;
            if (uvs.Length != vertexCount) uvs = new Vector2[vertexCount];

            var geo = inst.Geometry;
            var mask = inst.Mask;

            // 预先算出每个顶点是否可能被遮罩影响，跳过完全无影响的顶点以省时间。
            // 若调用方给了 triangleFilter（= 指定材质槽 / Submesh），则只让该 Submesh 的顶点参与，
            // 避免共享 UV 空间的其它材质槽被误带动。
            var inSubmesh = new bool[vertexCount];
            if (triangleFilter != null)
            {
                for (var i = 0; i < triangleFilter.Length; i++)
                {
                    var index = triangleFilter[i];
                    if (index >= 0 && index < vertexCount) inSubmesh[index] = true;
                }
            }

            var affected = new bool[vertexCount];
            for (var i = 0; i < vertexCount; i++)
            {
                if (triangleFilter != null && !inSubmesh[i]) continue;

                var uv = uvs[i];
                affected[i] = mask.SamplePull(uv.x, uv.y) > 1e-4f || mask.SamplePinch(uv.x, uv.y) > 1e-4f;
            }

            var pullRadius = geo.referencePlugRadius;
            var releaseDepth = geo.GetEffectiveReleaseDepth();

            for (var frame = 0; frame < FrameWeights.Length; frame++)
            {
                var t = FrameWeights[frame] / 100f;
                var depth = Mathf.Lerp(geo.pullStartDepth, releaseDepth, t);
                var p = SpsTugDeformationMath.BuildBakeParams(inst, depth, 1f, pullRadius);

                var deltaVertices = new Vector3[vertexCount];
                for (var i = 0; i < vertexCount; i++)
                {
                    if (!affected[i]) continue;

                    var uv = uvs[i];
                    var newPos = SpsTugDeformationMath.Evaluate(
                        vertices[i],
                        mask.SamplePull(uv.x, uv.y),
                        mask.SamplePinch(uv.x, uv.y),
                        mask.SampleStiffness(uv.x, uv.y),
                        p);

                    deltaVertices[i] = newPos - vertices[i];
                }

                // 不写 deltaNormals（传 null），完整保留模型原始法线，避免出现异常阴影
                mesh.AddBlendShapeFrame(pullShapeName, FrameWeights[frame], deltaVertices, null, null);
            }

            // 推入/回弹过冲形态键：沿拔出轴反向轻微内陷，配合崩开回弹的果冻过冲
            {
                var p = SpsTugDeformationMath.BuildBakeParams(inst, releaseDepth, -0.45f, pullRadius);
                var deltaVertices = new Vector3[vertexCount];
                for (var i = 0; i < vertexCount; i++)
                {
                    if (!affected[i]) continue;

                    var uv = uvs[i];
                    var newPos = SpsTugDeformationMath.Evaluate(
                        vertices[i],
                        mask.SamplePull(uv.x, uv.y),
                        mask.SamplePinch(uv.x, uv.y),
                        mask.SampleStiffness(uv.x, uv.y),
                        p);

                    deltaVertices[i] = newPos - vertices[i];
                }

                mesh.AddBlendShapeFrame(pushInShapeName, 100f, deltaVertices, null, null);
            }
        }
    }
}
