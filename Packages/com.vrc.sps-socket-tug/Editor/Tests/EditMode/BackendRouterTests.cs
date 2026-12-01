using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Vrc.SpsSocketTug.Editor.Backends;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.Tests.EditMode
{
    /// <summary>
    /// Auto 路由的回归测试：
    ///  · Unity 内置材质 + Auto → 路径 A；
    ///  · lilToon + Auto → 路径 B（保守，绝不擅自重编材质）；
    ///  · lilToon + Auto (Aggressive) → 路径 A（同源细分适配器）；
    ///  · 用户显式指定 → 尊重用户选择。
    /// </summary>
    public class BackendRouterTests
    {
        private GameObject _avatarRoot;
        private GameObject _body;
        private SkinnedMeshRenderer _smr;
        private Vrc.SpsSocketTug.SpsSocketTugComponent _component;
        private Texture2D _maskTexture;

        [SetUp]
        public void SetUp()
        {
            _avatarRoot = new GameObject("RouterTestAvatar");

            _body = new GameObject("Body");
            _body.transform.SetParent(_avatarRoot.transform, false);
            _smr = _body.AddComponent<SkinnedMeshRenderer>();
            _smr.sharedMesh = BuildGridMesh(12, 0.05f);
            _smr.sharedMaterials = new[] { new Material(Shader.Find("Standard")) { name = "RouterBodyMat" } };
            _smr.localBounds = new Bounds(Vector3.zero, new Vector3(0.2f, 0.2f, 0.2f));

            var tugGo = new GameObject("SPS Socket Tug");
            tugGo.transform.SetParent(_avatarRoot.transform, false);
            _component = tugGo.AddComponent<Vrc.SpsSocketTug.SpsSocketTugComponent>();
            _component.targetMesh = _smr;

            _maskTexture = BuildWhiteMask(16);
        }

        [TearDown]
        public void TearDown()
        {
            if (_avatarRoot != null) Object.DestroyImmediate(_avatarRoot);
            if (_maskTexture != null) Object.DestroyImmediate(_maskTexture);
        }

        private SpsTugInstance MakeInstance(Material material, Vrc.SpsSocketTug.SpsTugBackendMode mode)
        {
            _smr.sharedMaterials = new[] { material };
            _component.backendMode = mode;
            _component.stretchMask = _maskTexture;

            var mask = SpsTugMask.Load(_maskTexture, Vrc.SpsSocketTug.SpsTugMaskChannelMode.FourChannelRGBA);

            return new SpsTugInstance
            {
                Id = "01",
                Component = _component,
                AvatarRoot = _avatarRoot,
                Renderer = _smr,
                Mesh = _smr.sharedMesh,
                Mask = mask,
                SubmeshIndex = 0,
                Socket = new SpsTugSocketInfo
                {
                    Owner = _component.gameObject,
                    OriginLocal = Vector3.zero,
                    OutwardAxisLocal = Vector3.forward,
                    WorldScale = 1f
                }
            };
        }

        [Test]
        public void Auto_WithUnityBuiltin_ChoosesPathA()
        {
            var material = new Material(Shader.Find("Standard"));
            var instance = MakeInstance(material, Vrc.SpsSocketTug.SpsTugBackendMode.Auto);

            var mode = SpsTugBackendRouter.Resolve(instance);

            Assert.AreEqual(Vrc.SpsSocketTug.SpsTugBackendMode.GpuShaderTessellation, mode,
                "Unity 内置材质在 Auto 下应优先路径 A");
            Object.DestroyImmediate(material);
        }

        [Test]
        public void Auto_WithLilToon_FallsBackToPathB()
        {
            var lilToon = FindLilToonShader();
            if (lilToon == null)
            {
                Assert.Ignore("当前工程未安装 lilToon，跳过");
            }

            var material = new Material(lilToon);
            var instance = MakeInstance(material, Vrc.SpsSocketTug.SpsTugBackendMode.Auto);

            var mode = SpsTugBackendRouter.Resolve(instance);

            Assert.AreEqual(Vrc.SpsSocketTug.SpsTugBackendMode.BuildTimeSubdivBlendShape, mode,
                "lilToon 在保守 Auto 下必须回退路径 B（零材质侵入）");
            Object.DestroyImmediate(material);
        }

        [Test]
        public void AutoAggressive_WithLilToon_ChoosesPathA()
        {
            var lilToon = FindLilToonShader();
            if (lilToon == null)
            {
                Assert.Ignore("当前工程未安装 lilToon，跳过");
            }

            var material = new Material(lilToon);
            var instance = MakeInstance(material, Vrc.SpsSocketTug.SpsTugBackendMode.AutoAggressive);

            var mode = SpsTugBackendRouter.Resolve(instance);

            Assert.AreEqual(Vrc.SpsSocketTug.SpsTugBackendMode.GpuShaderTessellation, mode,
                "Auto (Aggressive) 下 lilToon 应走同源细分（路径 A）");
            Object.DestroyImmediate(material);
        }

        [Test]
        public void Auto_WithPoiyomi_FallsBackToPathB()
        {
            var poi = FindPoiyomiShader();
            if (poi == null)
            {
                Assert.Ignore("当前工程未安装 Poiyomi，跳过");
            }

            var material = new Material(poi);
            var instance = MakeInstance(material, Vrc.SpsSocketTug.SpsTugBackendMode.Auto);

            var mode = SpsTugBackendRouter.Resolve(instance);

            Assert.AreEqual(Vrc.SpsSocketTug.SpsTugBackendMode.BuildTimeSubdivBlendShape, mode,
                "Poiyomi 在保守 Auto 下必须回退路径 B（零材质侵入）");
            Object.DestroyImmediate(material);
        }

        [Test]
        public void AutoAggressive_WithPoiyomi_ChoosesPathA()
        {
            var poi = FindPoiyomiShader();
            if (poi == null)
            {
                Assert.Ignore("当前工程未安装 Poiyomi，跳过");
            }

            var material = new Material(poi);
            var instance = MakeInstance(material, Vrc.SpsSocketTug.SpsTugBackendMode.AutoAggressive);

            var mode = SpsTugBackendRouter.Resolve(instance);

            Assert.AreEqual(Vrc.SpsSocketTug.SpsTugBackendMode.GpuShaderTessellation, mode,
                "Auto (Aggressive) 下 Poiyomi 应走同源细分（路径 A）");
            Object.DestroyImmediate(material);
        }

        [Test]
        public void ExplicitChoice_IsAlwaysRespected()
        {
            var material = new Material(Shader.Find("Standard"));
            var instance = MakeInstance(material, Vrc.SpsSocketTug.SpsTugBackendMode.ProceduralBonePhysBone);

            var mode = SpsTugBackendRouter.Resolve(instance);

            Assert.AreEqual(Vrc.SpsSocketTug.SpsTugBackendMode.ProceduralBonePhysBone, mode,
                "用户显式选择必须被尊重（哪怕不推荐）");
            Object.DestroyImmediate(material);
        }

        private static Shader FindLilToonShader()
        {
            var names = new[]
            {
                "Hidden/lilToon",
                "Hidden/lilToonCutout",
                "Hidden/lilToonCutoutOutline",
                "Hidden/lilToonTransparentOutline",
                "Hidden/lilToonTransparent"
            };

            foreach (var name in names)
            {
                var shader = Shader.Find(name);
                if (shader != null) return shader;
            }

            return null;
        }

        private static Shader FindPoiyomiShader()
        {
            var names = new[]
            {
                ".poiyomi/Poiyomi Toon",
                ".poiyomi/Old Versions/9.3/Poiyomi Toon"
            };

            foreach (var name in names)
            {
                var shader = Shader.Find(name);
                if (shader != null) return shader;
            }

            return null;
        }
        private static Mesh BuildGridMesh(int n, float half)
        {
            var vertices = new Vector3[(n + 1) * (n + 1)];
            var normals = new Vector3[vertices.Length];
            var tangents = new Vector4[vertices.Length];
            var uvs = new Vector2[vertices.Length];

            for (var y = 0; y <= n; y++)
            {
                for (var x = 0; x <= n; x++)
                {
                    var i = y * (n + 1) + x;
                    var u = (float)x / n;
                    var v = (float)y / n;
                    vertices[i] = new Vector3(Mathf.Lerp(-half, half, u), Mathf.Lerp(-half, half, v), 0f);
                    normals[i] = Vector3.forward;
                    tangents[i] = new Vector4(1f, 0f, 0f, -1f);
                    uvs[i] = new Vector2(u, v);
                }
            }

            var triangles = new List<int>();
            for (var y = 0; y < n; y++)
            {
                for (var x = 0; x < n; x++)
                {
                    var i0 = y * (n + 1) + x;
                    var i1 = i0 + 1;
                    var i2 = i0 + (n + 1);
                    var i3 = i2 + 1;
                    triangles.Add(i0); triangles.Add(i2); triangles.Add(i1);
                    triangles.Add(i1); triangles.Add(i2); triangles.Add(i3);
                }
            }

            var mesh = new Mesh { name = "RouterGrid" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetTangents(tangents);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            return mesh;
        }

        /// <summary>全白遮罩：pull/pinch/tess 全 1（保证路径 A 的「遮罩覆盖」检查通过）。</summary>
        private static Texture2D BuildWhiteMask(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, true) { name = "RouterWhiteMask" };
            var pixels = new Color[size * size];
            for (var i = 0; i < pixels.Length; i++) pixels[i] = Color.white;
            tex.SetPixels(pixels);
            tex.Apply(false, false);
            return tex;
        }
    }
}
