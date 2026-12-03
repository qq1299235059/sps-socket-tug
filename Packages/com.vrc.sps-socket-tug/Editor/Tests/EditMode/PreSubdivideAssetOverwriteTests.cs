using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Vrc.SpsSocketTug.Editor.Tools;

namespace Vrc.SpsSocketTug.Editor.Tests.EditMode
{
    /// <summary>
    /// 回归测试：第三方插件生成的孤立 Skinned Mesh 资产（含 bindposes、骨骼权重、形态键、多维 UV）
    /// 在首次预细分 → 还原 → 换遮罩二次覆盖同名资产（顶点数变化）后，
    /// 必须保持完整的顶点步长、蒙皮流、形态键与权重，绝不触发 GPU CopyBuffer / vertex stride 损坏。
    /// </summary>
    public class PreSubdivideAssetOverwriteTests
    {
        private GameObject _root;
        private Mesh _isolatedSourceMesh;
        private Texture2D _maskA;
        private Texture2D _maskB;
        private string _createdAssetPath;

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("PreSubdivOverwriteTestAvatar");
        }

        [TearDown]
        public void TearDown()
        {
            if (_root != null) Object.DestroyImmediate(_root);
            if (_isolatedSourceMesh != null) Object.DestroyImmediate(_isolatedSourceMesh);
            if (_maskA != null) Object.DestroyImmediate(_maskA);
            if (_maskB != null) Object.DestroyImmediate(_maskB);
            if (!string.IsNullOrEmpty(_createdAssetPath) && AssetDatabase.LoadAssetAtPath<Mesh>(_createdAssetPath) != null)
            {
                AssetDatabase.DeleteAsset(_createdAssetPath);
            }
        }

        [Test]
        public void OverwritingPreSubdividedIsolatedMesh_PreservesStrideSkinningAndWeights()
        {
            var bodyGo = new GameObject("Body");
            bodyGo.transform.SetParent(_root.transform, false);
            var boneGo = new GameObject("Hips");
            boneGo.transform.SetParent(_root.transform, false);

            var smr = bodyGo.AddComponent<SkinnedMeshRenderer>();
            _isolatedSourceMesh = BuildIsolatedSkinnedGridMesh(6, 0.05f);
            smr.sharedMesh = _isolatedSourceMesh;
            smr.bones = new[] { boneGo.transform };
            smr.rootBone = boneGo.transform;
            smr.SetBlendShapeWeight(0, 42.5f);

            var tug = _root.AddComponent<SpsSocketTugComponent>();
            tug.targetMesh = smr;
            _maskA = CreateMask(32, 0.45f);
            _maskB = CreateMask(32, 0.22f);

            // 第 1 次预细分（较大遮罩 -> 顶点数 N1）
            tug.stretchMask = _maskA;
            Assert.IsTrue(SpsTugPreSubdivideUtil.PreSubdivideAndSave(tug, 1, out var msg1), msg1);
            var mesh1 = smr.sharedMesh;
            Assert.IsNotNull(mesh1);
            _createdAssetPath = AssetDatabase.GetAssetPath(mesh1);
            var verts1 = mesh1.vertexCount;
            Assert.Greater(verts1, _isolatedSourceMesh.vertexCount);
            Assert.AreEqual(42.5f, smr.GetBlendShapeWeight(0), 1e-2f, "替换预细分网格应保留已有形态键权重");

            // 还原原始网格
            Assert.IsTrue(SpsTugPreSubdivideUtil.RestoreOriginalMesh(tug, out var restoreMsg), restoreMsg);
            Assert.AreSame(_isolatedSourceMesh, smr.sharedMesh);

            // 第 2 次预细分（较小遮罩 -> 覆盖同一路径且顶点数 N2 != N1，复现 CopySerialized 崩溃场景）
            tug.stretchMask = _maskB;
            Assert.IsTrue(SpsTugPreSubdivideUtil.PreSubdivideAndSave(tug, 1, out var msg2), msg2);
            var mesh2 = smr.sharedMesh;
            Assert.IsNotNull(mesh2);
            var verts2 = mesh2.vertexCount;
            Assert.Greater(verts2, _isolatedSourceMesh.vertexCount);
            Assert.AreNotEqual(verts1, verts2, "两次遮罩范围不同，应产生不同顶点数以覆盖重建路径");

            Assert.AreEqual(1, mesh2.bindposes.Length, "bindposes 必须在 Clear(false) 重建后完整保留");
            Assert.AreEqual(verts2, mesh2.GetBonesPerVertex().Length, "骨骼权重流长度必须与新顶点数精确一致");
            Assert.AreEqual(1, mesh2.blendShapeCount, "原生形态键必须完整保留");
            Assert.AreEqual(42.5f, smr.GetBlendShapeWeight(0), 1e-2f, "二次覆盖后仍应保留已有形态键权重");
            Assert.Greater(mesh2.GetVertexBufferStride(0), 0, "顶点缓冲步长必须合法非零");
            Assert.AreEqual(4, mesh2.GetVertexAttributeDimension(VertexAttribute.TexCoord2), "4D UV2 通道维度应无损保留");
        }

        private static Mesh BuildIsolatedSkinnedGridMesh(int n, float half)
        {
            var count = (n + 1) * (n + 1);
            var verts = new Vector3[count];
            var norms = new Vector3[count];
            var uvs = new Vector2[count];
            var uv2 = new List<Vector4>(count);
            var weights = new BoneWeight[count];

            for (var y = 0; y <= n; y++)
            {
                for (var x = 0; x <= n; x++)
                {
                    var i = y * (n + 1) + x;
                    var u = (float)x / n;
                    var v = (float)y / n;
                    verts[i] = new Vector3(Mathf.Lerp(-half, half, u), Mathf.Lerp(-half, half, v), 0f);
                    norms[i] = Vector3.forward;
                    uvs[i] = new Vector2(u, v);
                    uv2.Add(new Vector4(u, v, 0.5f, 1f));
                    weights[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                }
            }

            var tris = new List<int>();
            for (var y = 0; y < n; y++)
            {
                for (var x = 0; x < n; x++)
                {
                    var i0 = y * (n + 1) + x;
                    var i1 = i0 + 1;
                    var i2 = i0 + (n + 1);
                    var i3 = i2 + 1;
                    tris.Add(i0); tris.Add(i2); tris.Add(i1);
                    tris.Add(i1); tris.Add(i2); tris.Add(i3);
                }
            }

            var mesh = new Mesh { name = "未命名_Fixed" };
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetUVs(2, uv2);
            mesh.SetTriangles(tris, 0);
            mesh.bindposes = new[] { Matrix4x4.identity };
            mesh.boneWeights = weights;

            var delta = new Vector3[count];
            for (var i = 0; i < count; i++) delta[i] = new Vector3(0f, 0f, 0.002f);
            mesh.AddBlendShapeFrame("Blink_Fixed", 100f, delta, null, null);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Texture2D CreateMask(int size, float radius)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
            var px = new Color[size * size];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var u = (x + 0.5f) / size - 0.5f;
                    var v = (y + 0.5f) / size - 0.5f;
                    var r = Mathf.Sqrt(u * u + v * v);
                    var w = Mathf.Clamp01(1f - r / radius);
                    px[y * size + x] = new Color(w, w, w, 1f);
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, false);
            return tex;
        }
    }
}
