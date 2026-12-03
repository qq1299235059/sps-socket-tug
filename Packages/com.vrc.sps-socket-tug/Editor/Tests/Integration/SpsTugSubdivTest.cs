using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using com.vrcfury.api;
using Vrc.SpsSocketTug.Editor.Backends.PathB;

namespace Vrc.SpsSocketTug.Editor.Tests
{
    /// <summary>
    /// 路径 B 的"构建期无裂缝细分"自检：
    /// 走一遍真实 NDMF 构建，断言细分后网格水密（无 T 型点/边界洞）、顶点数增加、
    /// 形态键帧仍然完整且边缘位移收敛为 0。
    /// </summary>
    internal static class SpsTugSubdivTest
    {
        private const string AvatarName = "__SpsTug_Subdiv_Avatar";
        private const string ReportPrefix = "[SPS Socket Tug][SubdivTest]";

#if SPS_TUG_DEV_MENU
        [MenuItem("Tools/SPS Socket Tug/开发者测试 (Dev)/Run Conformal Subdivision Test", priority = 203)]
#endif
        public static void RunFromMenu()
        {
            var ok = Run(out var report);
            if (ok) Debug.Log(ReportPrefix + " PASS\n" + report);
            else Debug.LogError(ReportPrefix + " FAIL\n" + report);
            EditorUtility.DisplayDialog("SPS Socket Tug", ok ? "细分自检通过，详见 Console。" : "细分自检失败，详见 Console。", "OK");
        }

        public static bool RunStrict()
        {
            if (Run(out var report))
            {
                Debug.Log(ReportPrefix + " PASS\n" + report);
                return true;
            }

            Debug.LogError(ReportPrefix + " FAIL\n" + report);
            throw new InvalidOperationException("Conformal subdivision test failed:\n" + report);
        }

        public static bool Run(out string report)
        {
            var sb = new StringBuilder();
            var failures = new List<string>();
            GameObject root = null;
            Texture2D mask = null;

            try
            {
                root = new GameObject(AvatarName);
                root.AddComponent<VRCAvatarDescriptor>();

                var bodyGo = new GameObject("Body");
                bodyGo.transform.SetParent(root.transform, false);
                var smr = bodyGo.AddComponent<SkinnedMeshRenderer>();
                var original = BuildGridMesh(16, 0.05f);
                smr.sharedMesh = original;
                smr.sharedMaterials = new[] { new Material(Shader.Find("Standard")) };
                smr.localBounds = new Bounds(Vector3.zero, new Vector3(0.2f, 0.2f, 0.2f));

                var socketGo = new GameObject("SPS Socket");
                socketGo.transform.SetParent(root.transform, false);
                FuryComponents.CreateSocket(socketGo);

                // 遮罩只覆盖中心区域，留出足够的外围"静止皮肤"来验证绿色过渡缝合
                mask = CreateMask(64, 0.35f);

                var tugGo = new GameObject("SPS Socket Tug");
                tugGo.transform.SetParent(root.transform, false);
                var tug = tugGo.AddComponent<Vrc.SpsSocketTug.SpsSocketTugComponent>();
                tug.targetSpsSocket = socketGo;
                tug.targetMesh = smr;
                tug.stretchMask = mask;
                tug.backendMode = Vrc.SpsSocketTug.SpsTugBackendMode.BuildTimeSubdivBlendShape;
                tug.tessellation.buildTimeSubdivLevels = 1;
                tug.tessellation.autoDetectSubmeshIndex = true;
                tug.geometry.autoDetectAxisPolarity = false;
                tug.geometry.maxPullDistance = 0.02f;

                AvatarProcessor.ProcessAvatar(root);

                var mesh = smr.sharedMesh;
                sb.AppendLine($"verts {original.vertexCount} -> {mesh.vertexCount}, tris {original.triangles.Length / 3} -> {mesh.triangles.Length / 3}");
                if (mesh.vertexCount <= original.vertexCount)
                {
                    failures.Add("细分后顶点数没有增加（细分没有生效）");
                }

                // 这是一个开放平面网格，边界边天然只被 1 个三角形使用，
                // 因此这里检查的是「内部非流形边」而不是整体闭合性。
                var edgeUse = new Dictionary<long, int>();
                var triangles = mesh.triangles;
                for (var i = 0; i + 2 < triangles.Length; i += 3)
                {
                    AddEdge(edgeUse, triangles[i], triangles[i + 1]);
                    AddEdge(edgeUse, triangles[i + 1], triangles[i + 2]);
                    AddEdge(edgeUse, triangles[i + 2], triangles[i]);
                }

                var overUsed = edgeUse.Count(kv => kv.Value > 2);
                var boundary = edgeUse.Count(kv => kv.Value == 1);
                sb.AppendLine($"edges={edgeUse.Count} boundaryEdges={boundary} overUsedEdges={overUsed}");
                if (overUsed > 0) failures.Add($"存在 {overUsed} 条被 3 个以上三角形共用的非流形边");
                if (mesh.triangles.Any(t => t < 0 || t >= mesh.vertexCount)) failures.Add("三角形索引越界");

                // 新顶点属性正确性：本测试网格的 UV 与位置是线性对应的，可反推校验
                var uvsCheck = mesh.uv;
                var vertsCheck = mesh.vertices;
                var worstUvMismatch = 0f;
                var badAttrs = 0;
                for (var i = 0; i < vertsCheck.Length && i < uvsCheck.Length; i++)
                {
                    var expectedU = (vertsCheck[i].x + 0.05f) / 0.1f;
                    var expectedV = (vertsCheck[i].y + 0.05f) / 0.1f;
                    var mismatch = Mathf.Max(Mathf.Abs(uvsCheck[i].x - expectedU), Mathf.Abs(uvsCheck[i].y - expectedV));
                    worstUvMismatch = Mathf.Max(worstUvMismatch, mismatch);
                    if (mismatch > 0.01f) badAttrs++;
                }

                sb.AppendLine($"worstUvMismatch={worstUvMismatch:F4} vertsWithBadUv={badAttrs}");
                if (worstUvMismatch > 0.01f) failures.Add($"细分后 UV 与位置不一致（{badAttrs} 个顶点），新顶点属性插值有误");

                if (!ConformalMeshSubdivider.ValidateWatertight(mesh, true, out var error))
                {
                    failures.Add("细分后网格拓扑异常：" + error);
                }
                else
                {
                    sb.AppendLine("watertight(allowBoundary)=OK");
                }

                var shapeNames = new List<string>();
                for (var i = 0; i < mesh.blendShapeCount; i++) shapeNames.Add(mesh.GetBlendShapeName(i));
                var pullShape = shapeNames.FirstOrDefault(n => n.Contains("SPS_Tug_Auto_Pull"));
                if (pullShape == null)
                {
                    failures.Add("细分后没有生成拉出形态键");
                }
                else
                {
                    var index = mesh.GetBlendShapeIndex(pullShape);
                    sb.AppendLine($"shape='{pullShape}' frames={mesh.GetBlendShapeFrameCount(index)}");
                    var delta = new Vector3[mesh.vertexCount];
                    var deltaN = new Vector3[mesh.vertexCount];
                    var deltaT = new Vector3[mesh.vertexCount];
                    mesh.GetBlendShapeFrameVertices(index, mesh.GetBlendShapeFrameCount(index) - 1, delta, deltaN, deltaT);

                    var nan = delta.Any(d => float.IsNaN(d.x) || float.IsNaN(d.y) || float.IsNaN(d.z));
                    if (nan) failures.Add("细分后形态键位移出现 NaN");

                    var uvs = mesh.uv;
                    var maxRim = 0f;
                    var maxCenter = 0f;
                    for (var i = 0; i < delta.Length && i < uvs.Length; i++)
                    {
                        var radial = new Vector2(uvs[i].x - 0.5f, uvs[i].y - 0.5f).magnitude;
                        if (radial < 0.1f) maxCenter = Mathf.Max(maxCenter, delta[i].magnitude);
                        if (radial > 0.45f) maxRim = Mathf.Max(maxRim, delta[i].magnitude);
                    }

                    sb.AppendLine($"centerDelta={maxCenter:F5} rimDelta={maxRim:F6}");
                    if (maxCenter < 1e-5f) failures.Add("细分后中心区没有位移");
                    if (maxRim > 1e-5f)
                    {
                        // 打印最外圈位移最大的几个顶点，便于判断是遮罩采样错位还是属性插值错位
                        var rimSamples = new List<(float radial, float delta, Vector2 uv, Vector3 pos)>();
                        for (var i = 0; i < delta.Length && i < uvs.Length; i++)
                        {
                            var radial = new Vector2(uvs[i].x - 0.5f, uvs[i].y - 0.5f).magnitude;
                            if (radial > 0.45f && delta[i].magnitude > 1e-6f)
                            {
                                rimSamples.Add((radial, delta[i].magnitude, uvs[i], vertsCheck[i]));
                            }
                        }

                        rimSamples.Sort((a, b) => b.delta.CompareTo(a.delta));
                        sb.AppendLine($"rimAffected={rimSamples.Count}");
                        var reloaded = Vrc.SpsSocketTug.Editor.Core.SpsTugMask.Load(mask, tug.maskChannelMode);
                        foreach (var s in rimSamples.Take(5))
                        {
                            var pull = reloaded.SamplePull(s.uv.x, s.uv.y);
                            var pinch = reloaded.SamplePinch(s.uv.x, s.uv.y);
                            sb.AppendLine($"  rim vertex uv=({s.uv.x:F3},{s.uv.y:F3}) pos=({s.pos.x:F4},{s.pos.y:F4}) radial={s.radial:F3} delta={s.delta:F6} maskPull={pull:F4} maskPinch={pinch:F4}");
                        }

                        failures.Add($"细分后边缘区位移未收敛为 0（{rimSamples.Count} 个顶点受影响）");
                    }
                }

                var leftovers = root.GetComponentsInChildren<Vrc.SpsSocketTug.SpsSocketTugComponent>(true);
                if (leftovers.Length != 0) failures.Add("IEditorOnly 组件残留：" + leftovers.Length);
            }
            catch (Exception e)
            {
                failures.Add("异常：" + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace);
            }
            finally
            {
                if (root != null) UnityEngine.Object.DestroyImmediate(root);
                if (mask != null) UnityEngine.Object.DestroyImmediate(mask);
            }

            sb.AppendLine(failures.Count == 0 ? "RESULT: PASS" : "RESULT: FAIL (" + failures.Count + ")");
            foreach (var f in failures) sb.AppendLine("  - " + f);
            report = sb.ToString();
            return failures.Count == 0;
        }

        private static void AddEdge(Dictionary<long, int> edgeUse, int a, int b)
        {
            var lo = Mathf.Min(a, b);
            var hi = Mathf.Max(a, b);
            var key = ((long)lo << 32) | (uint)hi;
            edgeUse.TryGetValue(key, out var count);
            edgeUse[key] = count + 1;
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

            var mesh = new Mesh { name = "SubdivBody" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetTangents(tangents);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            return mesh;
        }

        /// <summary>GLSL 语义的 smoothstep(edge0, edge1, x)（注意 Unity 的 Mathf.SmoothStep 是插值语义，不能混用）。</summary>
        private static float SmoothStepRange(float edge0, float edge1, float x)
        {
            var t = Mathf.Clamp01((x - edge0) / Mathf.Max(1e-6f, edge1 - edge0));
            return t * t * (3f - 2f * t);
        }
        private static Texture2D CreateMask(int size, float innerRadius)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, true) { name = "SubdivMask" };
            var pixels = new Color[size * size];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var u = (x + 0.5f) / size - 0.5f;
                    var v = (y + 0.5f) / size - 0.5f;
                    var r = Mathf.Sqrt(u * u + v * v) * 2f;
                    var w = Mathf.Clamp01(1f - SmoothStepRange(innerRadius, innerRadius + 0.25f, r));
                    pixels[y * size + x] = new Color(w, w, w, 1f);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(false, false);
            return tex;
        }
    }
}
