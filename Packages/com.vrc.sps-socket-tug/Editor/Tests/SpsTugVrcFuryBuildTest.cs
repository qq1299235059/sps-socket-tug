using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase.Editor.BuildPipeline;
using com.vrcfury.api;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.Tests
{
    /// <summary>
    /// 「VRCFury 完整构建」自检（CI 友好）：
    /// 不依赖用户的 Avatar，自己搭一个最小 Avatar，然后走 **VRChat SDK 的真实预处理器链**
    /// （`VRCBuildPipelineCallbacks.OnPreprocessAvatar` → NDMF → 我们 → VRCFury），
    /// 验证合并后的 FX 控制器里确实保留了 `Tug/Pull` 图层、`Tug_SPS_*` 参数与注入写入曲线。
    ///
    /// 这是「Socket 实时数据 → 本工具参数」这条链路唯一的真实端到端验证。
    /// </summary>
    internal static class SpsTugVrcFuryBuildTest
    {
        private const string AvatarName = "__SpsTug_VRCFuryBuild_Avatar";
        private const string ReportPrefix = "[SPS Socket Tug][VrcFuryBuildTest]";

#if SPS_TUG_DEV_MENU
        [MenuItem("Tools/SPS Socket Tug/开发者测试 (Dev)/Run VRCFury Full-Build Test", priority = 208)]
#endif
        public static void RunFromMenu()
        {
            var ok = Run(out var report);
            if (ok) Debug.Log(ReportPrefix + " PASS\n" + report);
            else Debug.LogError(ReportPrefix + " FAIL\n" + report);
            EditorUtility.DisplayDialog("SPS Socket Tug",
                ok ? "VRCFury 完整构建自检通过，详见 Console。" : "VRCFury 完整构建自检失败，详见 Console。", "OK");
        }

        public static bool RunStrict()
        {
            if (Run(out var report))
            {
                Debug.Log(ReportPrefix + " PASS\n" + report);
                return true;
            }

            Debug.LogError(ReportPrefix + " FAIL\n" + report);
            throw new InvalidOperationException("VRCFury full-build test failed:\n" + report);
        }

        public static void RunBatchCli()
        {
            bool ok;
            string report;
            try
            {
                ok = Run(out report);
            }
            catch (Exception e)
            {
                ok = false;
                report = "EXCEPTION: " + e;
            }

            if (ok) Debug.Log(ReportPrefix + " PASS\n" + report);
            else Debug.LogError(ReportPrefix + " FAIL\n" + report);

            EditorApplication.Exit(ok ? 0 : 1);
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
                var descriptor = root.AddComponent<VRCAvatarDescriptor>();
                descriptor.ViewPosition = new Vector3(0f, 0.05f, 0.15f);
                BuildExpressions(descriptor);

                // 复现「真实 Avatar 根节点上本来就挂着 VRCFury 组件」的情形（例如 FixWriteDefaults）。
                // 若注入源被错误地沿父链解析到这个根节点，VRCFury 会报
                //   Cannot inject parameter '__sps_depth_local' ... the source does not support this parameter
                // 并中断整个构建 —— 这条用例就是用来锁死该回归的。
                FuryComponents.CreateFullController(root);

                var bodyGo = new GameObject("Body");
                bodyGo.transform.SetParent(root.transform, false);
                var smr = bodyGo.AddComponent<SkinnedMeshRenderer>();
                smr.sharedMesh = BuildGridMesh(20, 0.05f);
                smr.sharedMaterials = new[] { new Material(Shader.Find("Standard")) { name = "BuildBodyMat" } };
                smr.rootBone = root.transform;
                smr.bones = new Transform[0];
                smr.localBounds = new Bounds(Vector3.zero, new Vector3(0.3f, 0.3f, 0.3f));

                var socketGo = new GameObject("SPS Socket");
                socketGo.transform.SetParent(root.transform, false);
                FuryComponents.CreateSocket(socketGo);

                mask = CreateRadialMask(96, 0.35f);

                var tugGo = new GameObject("SPS Socket Tug");
                tugGo.transform.SetParent(root.transform, false);
                var tug = tugGo.AddComponent<Vrc.SpsSocketTug.SpsSocketTugComponent>();
                tug.targetSpsSocket = socketGo;
                tug.targetMesh = smr;
                tug.stretchMask = mask;
                tug.backendMode = Vrc.SpsSocketTug.SpsTugBackendMode.BuildTimeSubdivBlendShape;
                tug.geometry.autoDetectAxisPolarity = false;
                tug.geometry.maxPullDistance = 0.02f;

                var sw = System.Diagnostics.Stopwatch.StartNew();
                var success = false;
                try
                {
                    success = VRCBuildPipelineCallbacks.OnPreprocessAvatar(root);
                }
                catch (Exception e)
                {
                    failures.Add("预处理器链抛出异常：" + e.GetType().Name + ": " + e.Message);
                }

                sw.Stop();
                sb.AppendLine("preprocess=" + success + " elapsed=" + sw.ElapsedMilliseconds + "ms");
                if (!success) failures.Add("VRChat 预处理器链返回 false（详见 Console 的 VRCFury/SDK 报错）");

                var fx = GetFxController(root);
                if (fx == null)
                {
                    failures.Add("构建后 Avatar 的 FX 层为空");
                }
                else
                {
                    sb.AppendLine($"fx='{fx.name}' layers={fx.layers.Length} params={fx.parameters.Length}");

                    var tugLayer = fx.layers.FirstOrDefault(l => l.name != null && l.name.Contains("Tug/Pull"));
                    if (tugLayer == null) failures.Add("合并后的 FX 里没有 Tug/Pull 图层");
                    else sb.AppendLine("tugLayer='" + tugLayer.name + "'");

                    var tugParams = fx.parameters.Where(p => p.name != null &&
                        p.name.IndexOf("Tug_SPS_", StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
                    sb.AppendLine("tugParams=" + string.Join(",", tugParams.Select(p => p.name)));
                    if (tugParams.Length < 3) failures.Add("Tug_SPS_* 参数少于 3 个");

                    var writes = 0;
                    foreach (var layer in fx.layers)
                    {
                        if (layer.stateMachine == null) continue;
                        foreach (var child in layer.stateMachine.states)
                        {
                            foreach (var binding in EnumerateCurveBindings(child.state.motion))
                            {
                                if (binding.propertyName != null &&
                                    binding.propertyName.IndexOf("Tug_SPS_", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    writes++;
                                }
                            }
                        }
                    }

                    sb.AppendLine("injectedParamWrites=" + writes);
                    if (writes == 0) failures.Add("找不到写入 Tug_SPS_* 的曲线（VRCFury 注入未生效）");

                    var blendShapeCurves = 0;
                    foreach (var layer in fx.layers)
                    {
                        if (layer.stateMachine == null) continue;
                        foreach (var child in layer.stateMachine.states)
                        {
                            foreach (var binding in EnumerateCurveBindings(child.state.motion))
                            {
                                if (binding.propertyName != null &&
                                    binding.propertyName.StartsWith("blendShape.SPS_Tug_Auto_Pull", StringComparison.Ordinal))
                                {
                                    blendShapeCurves++;
                                }
                            }
                        }
                    }

                    sb.AppendLine("blendShapeCurves=" + blendShapeCurves);
                    if (blendShapeCurves == 0) failures.Add("合并后的 FX 里没有驱动 SPS_Tug_Auto_Pull 形态键的曲线");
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

        private static void BuildExpressions(VRCAvatarDescriptor descriptor)
        {
            var prms = ScriptableObject.CreateInstance<VRCExpressionParameters>();
            prms.parameters = new VRCExpressionParameters.Parameter[0];
            descriptor.expressionParameters = prms;

            var menu = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
            descriptor.expressionsMenu = menu;

            descriptor.customExpressions = true;

            var layers = new VRCAvatarDescriptor.CustomAnimLayer[8];
            for (var i = 0; i < layers.Length; i++)
            {
                layers[i] = new VRCAvatarDescriptor.CustomAnimLayer
                {
                    type = (VRCAvatarDescriptor.AnimLayerType)i,
                    isDefault = true
                };
            }

            descriptor.baseAnimationLayers = layers;
            descriptor.specialAnimationLayers = new VRCAvatarDescriptor.CustomAnimLayer[0];
        }

        private static AnimatorController GetFxController(GameObject avatar)
        {
            var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
            if (descriptor == null || descriptor.baseAnimationLayers == null) return null;

            var layer = descriptor.baseAnimationLayers
                .FirstOrDefault(l => l.type == VRCAvatarDescriptor.AnimLayerType.FX);
            return layer.animatorController as AnimatorController;
        }

        private static IEnumerable<EditorCurveBinding> EnumerateCurveBindings(Motion motion)
        {
            if (motion == null) yield break;

            if (motion is AnimationClip clip)
            {
                foreach (var b in AnimationUtility.GetCurveBindings(clip)) yield return b;
                yield break;
            }

            if (motion is BlendTree tree)
            {
                foreach (var child in tree.children)
                {
                    foreach (var b in EnumerateCurveBindings(child.motion)) yield return b;
                }
            }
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

            var mesh = new Mesh { name = "VrcFuryBuildBody" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetTangents(tangents);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            return mesh;
        }

        private static Texture2D CreateRadialMask(int size, float innerRadius)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, true) { name = "VrcFuryBuildMask" };
            var pixels = new Color[size * size];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var u = (x + 0.5f) / size - 0.5f;
                    var v = (y + 0.5f) / size - 0.5f;
                    var r = Mathf.Sqrt(u * u + v * v) * 2f;
                    var t = Mathf.Clamp01((r - innerRadius) / 0.25f);
                    var smooth = t * t * (3f - 2f * t);
                    var w = 1f - smooth;
                    pixels[y * size + x] = new Color(w, w, w, 1f);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(false, false);
            return tex;
        }
    }
}
