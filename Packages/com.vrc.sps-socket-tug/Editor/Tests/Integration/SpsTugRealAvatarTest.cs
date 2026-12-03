using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase.Editor.BuildPipeline;
using Vrc.SpsSocketTug.Editor.Core;
using com.vrcfury.api;

namespace Vrc.SpsSocketTug.Editor.Tests
{
    /// <summary>
    /// 真实 Avatar 集成验证：
    /// 在选中（或场景中第一个）Avatar 的**场景内克隆**上临时挂载 SPS Socket + 本工具组件，
    /// 然后走 VRChat SDK 的完整预处理器链（NDMF + VRCFury 全部介入），
    /// 检查合并后的 FX 控制器里是否真的保留了我们的图层与参数。
    ///
    /// 意义：VRCFury 的 `Inject Parameters` 在解析失败时会直接抛异常，
    /// 因此「构建成功 + 图层存在」即证明 Depth / Plug Radius / Velocity 三条注入链路全部打通。
    ///
    /// 不修改原 Avatar、不修改任何磁盘资产；测试结束自动销毁克隆。
    /// </summary>
    internal static class SpsTugRealAvatarTest
    {
        private const string ReportPrefix = "[SPS Socket Tug][RealAvatarTest]";

#if SPS_TUG_DEV_MENU
        [MenuItem("Tools/SPS Socket Tug/开发者测试 (Dev)/Run Real-Avatar Integration Test (VRCFury build)", priority = 201)]
#endif
        public static void RunFromMenu()
        {
            var avatar = FindAvatar();
            if (avatar == null)
            {
                EditorUtility.DisplayDialog("SPS Socket Tug", "没有找到带有 VRCAvatarDescriptor 的 Avatar。", "OK");
                return;
            }

            var ok = Run(avatar, out var report);
            if (ok) Debug.Log(ReportPrefix + " PASS\n" + report);
            else Debug.LogError(ReportPrefix + " FAIL\n" + report);
            EditorUtility.DisplayDialog("SPS Socket Tug", ok ? "真实 Avatar 集成测试通过，详见 Console。" : "集成测试失败，详见 Console。", "OK");
        }

        public static bool RunStrict()
        {
            var avatar = FindAvatar();
            if (avatar == null) throw new InvalidOperationException("No avatar found in scene.");

            if (Run(avatar, out var report))
            {
                Debug.Log(ReportPrefix + " PASS\n" + report);
                return true;
            }

            Debug.LogError(ReportPrefix + " FAIL\n" + report);
            throw new InvalidOperationException("Real avatar integration test failed:\n" + report);
        }

        public static bool Run(GameObject avatarRoot, out string report)
        {
            var sb = new StringBuilder();
            var failures = new List<string>();
            GameObject clone = null;
            var originalScene = avatarRoot.scene;

            try
            {
                // 1. 场景内克隆（不触碰原 Avatar）
                clone = UnityEngine.Object.Instantiate(avatarRoot);
                clone.name = avatarRoot.name + "__SpsTugTestClone";
                SceneManager.MoveGameObjectToScene(clone, originalScene);
                clone.SetActive(true);

                var body = FindBody(clone);
                if (body == null)
                {
                    failures.Add("克隆中找不到名为 Body 的 SkinnedMeshRenderer");
                    report = sb.ToString();
                    return false;
                }

                sb.AppendLine("body=" + body.gameObject.name + " verts=" + body.sharedMesh.vertexCount +
                              " readable=" + body.sharedMesh.isReadable + " submeshes=" + body.sharedMesh.subMeshCount);

                // 2. 临时 Socket（放在身体包围盒中心，朝 +Z）
                var socketGo = new GameObject("__SpsTugTestSocket");
                socketGo.transform.SetParent(clone.transform, false);
                socketGo.transform.position = body.bounds.center + Vector3.forward * 0.02f;
                socketGo.transform.rotation = Quaternion.LookRotation(Vector3.forward, Vector3.up);
                FuryComponents.CreateSocket(socketGo);

                // 3. 临时遮罩（UV 中心一块圆斑；只为打通链路，不追求视觉效果）
                var mask = CreateTestMask(256);

                // 4. 组件
                var tugGo = new GameObject("__SpsTugTestComponent");
                tugGo.transform.SetParent(clone.transform, false);
                var tug = tugGo.AddComponent<Vrc.SpsSocketTug.SpsSocketTugComponent>();
                tug.targetSpsSocket = socketGo;
                tug.targetMesh = body;
                tug.stretchMask = mask;
                tug.backendMode = Vrc.SpsSocketTug.SpsTugBackendMode.BuildTimeSubdivBlendShape;
                tug.tessellation.buildTimeSubdivLevels = 0;
                tug.tessellation.autoDetectSubmeshIndex = true;
                tug.geometry.autoDetectAxisPolarity = false;
                tug.geometry.maxPullDistance = 0.02f;

                // 5. 走完整预处理器链（NDMF + VRCFury）
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var success = VRCBuildPipelineCallbacks.OnPreprocessAvatar(clone);
                sw.Stop();
                sb.AppendLine("preprocess=" + success + " elapsed=" + sw.ElapsedMilliseconds + "ms");
                if (!success)
                {
                    failures.Add("VRCBuildPipelineCallbacks.OnPreprocessAvatar 返回 false（见 Console 中的构建错误）");
                }

                // 6. 检查合并后的 FX 层
                var descriptor = clone.GetComponent<VRCAvatarDescriptor>();
                if (descriptor == null)
                {
                    failures.Add("克隆上没有 VRCAvatarDescriptor");
                }
                else
                {
                    var fxLayer = descriptor.baseAnimationLayers
                        .FirstOrDefault(l => l.type == VRCAvatarDescriptor.AnimLayerType.FX);
                    var fx = fxLayer.animatorController as UnityEditor.Animations.AnimatorController;
                    if (fx == null)
                    {
                        failures.Add("构建后 Avatar 的 FX 层为空");
                    }
                    else
                    {
                        sb.AppendLine("fx='{0}' layers={1} params={2}".Replace("{0}", fx.name)
                            .Replace("{1}", fx.layers.Length.ToString())
                            .Replace("{2}", fx.parameters.Length.ToString()));

                        var tugLayers = fx.layers.Where(l => l.name != null && l.name.Contains("Tug/Pull")).ToArray();
                        if (tugLayers.Length == 0)
                        {
                            failures.Add("合并后的 FX 控制器里没有 Tug/Pull 图层（图层在 VRCFury 合并过程中丢失）");
                        }
                        else
                        {
                            sb.AppendLine("tugPullLayer=" + tugLayers[0].name);
                            var sm = tugLayers[0].stateMachine;
                            var stateNames = sm == null ? new string[0] : sm.states.Select(s => s.state.name).ToArray();
                            sb.AppendLine("states=" + string.Join(",", stateNames));
                            if (sm == null || !stateNames.Contains("Latched"))
                            {
                                failures.Add("合并后的 Tug/Pull 图层缺少 Latched 状态");
                            }
                        }

                        // VRCFury 会为每个实例加唯一前缀（如 "[VF137] "），因此按包含匹配
                        var tugParams = fx.parameters.Where(p => p.name != null &&
                            p.name.IndexOf("Tug_SPS_", StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
                        sb.AppendLine("tugParams=" + string.Join(",", tugParams.Select(p => p.name)));
                        if (tugParams.Length == 0)
                        {
                            failures.Add("合并后的 FX 控制器里没有任何 Tug_SPS_* 参数");
                        }
                        else if (tugParams.Length < 3)
                        {
                            failures.Add($"Tug_SPS_* 参数只有 {tugParams.Length} 个（Depth / PlugRadius / Velocity 应各一）");
                        }

                        // 注入链路验证：VRCFury 通过写参数（Animator 绑定）把 Socket 测量值灌进我们的参数。
                        // 只要找到任意一条写入 Tug_SPS_Depth 的曲线，就说明 Inject Parameters 已生效。
                        var injectedWrites = 0;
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
                                        injectedWrites++;
                                    }
                                }
                            }
                        }

                        sb.AppendLine("injectedParamWrites=" + injectedWrites);
                        if (injectedWrites == 0)
                        {
                            failures.Add("找不到任何写入 Tug_SPS_* 参数的动画曲线（VRCFury 参数注入可能未生效）");
                        }

                        var blendshapeCurves = 0;
                        foreach (var layer in fx.layers)
                        {
                            if (layer.stateMachine == null) continue;
                            foreach (var child in layer.stateMachine.states)
                            {
                                var clip = child.state.motion as AnimationClip;
                                if (clip == null) continue;
                                if (AnimationUtility.GetCurveBindings(clip).Any(c => c.propertyName.StartsWith("blendShape.SPS_Tug_Auto_Pull")))
                                {
                                    blendshapeCurves++;
                                }
                            }
                        }

                        sb.AppendLine("clipsWithTugBlendShapeCurves=" + blendshapeCurves);
                        if (blendshapeCurves == 0)
                        {
                            failures.Add("合并后的 FX 中找不到驱动 SPS_Tug_Auto_Pull 形态键的动画片段");
                        }
                    }
                }
            }
            catch (Exception e)
            {
                failures.Add("异常：" + e.GetType().Name + ": " + e.Message);
            }
            finally
            {
                if (clone != null) UnityEngine.Object.DestroyImmediate(clone);
            }

            sb.AppendLine(failures.Count == 0 ? "RESULT: PASS" : "RESULT: FAIL (" + failures.Count + ")");
            foreach (var f in failures) sb.AppendLine("  - " + f);
            report = sb.ToString();
            return failures.Count == 0;
        }

        private static IEnumerable<EditorCurveBinding> EnumerateCurveBindings(Motion motion)
        {
            if (motion == null) yield break;

            if (motion is AnimationClip clip)
            {
                foreach (var b in AnimationUtility.GetCurveBindings(clip)) yield return b;
                yield break;
            }

            if (motion is UnityEditor.Animations.BlendTree tree)
            {
                foreach (var child in tree.children)
                {
                    foreach (var b in EnumerateCurveBindings(child.motion)) yield return b;
                }
            }
        }

        private static GameObject FindAvatar()
        {
            var selected = Selection.activeGameObject;
            if (selected != null)
            {
                var desc = selected.GetComponentInParent<VRCAvatarDescriptor>();
                if (desc != null) return desc.gameObject;
            }

            var all = UnityEngine.Object.FindObjectsOfType<VRCAvatarDescriptor>();
            return all.Length > 0 ? all[0].gameObject : null;
        }

        private static SkinnedMeshRenderer FindBody(GameObject root)
        {
            var candidates = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var exact = candidates.FirstOrDefault(c => c.gameObject.name == "Body");
            if (exact != null) return exact;

            // 退而求其次：顶点数最多的（通常是身体）
            return candidates.OrderByDescending(c => c.sharedMesh != null ? c.sharedMesh.vertexCount : 0).FirstOrDefault();
        }

        /// <summary>GLSL 语义的 smoothstep(edge0, edge1, x)（注意 Unity 的 Mathf.SmoothStep 是插值语义，不能混用）。</summary>
        private static float SmoothStepRange(float edge0, float edge1, float x)
        {
            var t = Mathf.Clamp01((x - edge0) / Mathf.Max(1e-6f, edge1 - edge0));
            return t * t * (3f - 2f * t);
        }
        private static Texture2D CreateTestMask(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, true) { name = "__SpsTugTestMask" };
            var pixels = new Color[size * size];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var u = (x + 0.5f) / size - 0.5f;
                    var v = (y + 0.5f) / size - 0.5f;
                    var r = Mathf.Sqrt(u * u + v * v) * 2f;
                    var w = Mathf.Clamp01(1f - SmoothStepRange(0.5f, 0.95f, r));
                    pixels[y * size + x] = new Color(w, w, w, 1f);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(false, false);
            return tex;
        }
    }
}
