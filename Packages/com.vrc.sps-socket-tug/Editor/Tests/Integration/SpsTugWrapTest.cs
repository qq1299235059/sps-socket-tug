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

namespace Vrc.SpsSocketTug.Editor.Tests
{
    /// <summary>
    /// 包裹形态键 + 轮盘菜单（RadialPuppet）+ 联动修正形态键 端到端集成测试。
    /// 同时锁定 VRCExpressionsMenu RadialPuppet 必须使用 subParameters[0] 的回归，避免 Gesture Manager 越界崩溃。
    /// </summary>
    internal static class SpsTugWrapTest
    {
        private const string AvatarName = "__SpsTug_WrapTest_Avatar";
        private const string ReportPrefix = "[SPS Socket Tug][WrapTest]";
        private const string WrapShapeName = "Mouth_Open_Wrap";
        private const string FixShapeName = "Lip_Fix_Extra";
        private const string ToggleParam = "SPS_Tug_Enable";
        private const string WheelParam = "SPS_Tug_PlugFit";
        private const string ManualParam = "SPS_Tug_ManualPull";
        private const string ManualResetParam = "SPS_Tug_ManualPull_Reset";

#if SPS_TUG_DEV_MENU
        [MenuItem("Tools/SPS Socket Tug/开发者测试 (Dev)/Run Wrap & Radial Wheel Test", priority = 209)]
#endif
        public static void RunFromMenu()
        {
            var ok = Run(out var report);
            if (ok) Debug.Log(ReportPrefix + " PASS\n" + report);
            else Debug.LogError(ReportPrefix + " FAIL\n" + report);
            EditorUtility.DisplayDialog("SPS Socket Tug",
                ok ? "包裹与轮盘端到端自检通过，详见 Console。" : "包裹与轮盘端到端自检失败，详见 Console。", "OK");
        }

        public static bool RunStrict()
        {
            if (Run(out var report))
            {
                Debug.Log(ReportPrefix + " PASS\n" + report);
                return true;
            }

            Debug.LogError(ReportPrefix + " FAIL\n" + report);
            throw new InvalidOperationException("Wrap & Wheel test failed:\n" + report);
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

                var bodyGo = new GameObject("Body");
                bodyGo.transform.SetParent(root.transform, false);
                var smr = bodyGo.AddComponent<SkinnedMeshRenderer>();
                smr.sharedMesh = BuildGridMeshWithBlendShapes(12, 0.05f);
                smr.sharedMaterials = new[] { new Material(Shader.Find("Standard")) { name = "WrapBodyMat" } };
                smr.rootBone = root.transform;
                smr.bones = new Transform[0];
                smr.localBounds = new Bounds(Vector3.zero, new Vector3(0.3f, 0.3f, 0.3f));

                var socketGo = new GameObject("SPS Socket");
                socketGo.transform.SetParent(root.transform, false);
                FuryComponents.CreateSocket(socketGo);

                mask = CreateRadialMask(64, 0.35f);

                var tugGo = new GameObject("SPS Socket Tug");
                tugGo.transform.SetParent(root.transform, false);
                var tug = tugGo.AddComponent<SpsSocketTugComponent>();
                tug.targetSpsSocket = socketGo;
                tug.targetMesh = smr;
                tug.stretchMask = mask;
                tug.backendMode = SpsTugBackendMode.BuildTimeSubdivBlendShape;
                tug.geometry.autoDetectAxisPolarity = false;
                tug.geometry.maxPullDistance = 0.045f;

                tug.blendShapes.enableSystemToggle = true;
                tug.blendShapes.systemToggleParameter = ToggleParam;
                tug.blendShapes.systemToggleDefaultOn = true;
                tug.blendShapes.menuFolderName = "SPS 拉扯";

                tug.blendShapes.enableWrapWheel = true;
                tug.blendShapes.preTugBlendShapeName = WrapShapeName;
                tug.blendShapes.wrapWheelParameter = WheelParam;
                tug.blendShapes.wrapWheelDefaultValue = 0.5f;
                tug.blendShapes.wrapWheelMaxWeight = 85f;

                tug.blendShapes.enableManualPullWheel = true;
                tug.blendShapes.manualPullWheelParameter = ManualParam;
                tug.blendShapes.manualPullResetParameter = ManualResetParam;

                tug.blendShapes.extraBlendShapes.Add(new SpsTugExtraBlendShape
                {
                    blendShapeName = FixShapeName,
                    targetWeight = 60f,
                    scaleWithPull = true,
                    triggerPullDistance = 0.010f,
                    fullPullDistance = 0.025f,
                    holdDuringSnapBack = true
                });

                var success = VRCBuildPipelineCallbacks.OnPreprocessAvatar(root);
                sb.AppendLine("preprocess=" + success);
                if (!success) failures.Add("OnPreprocessAvatar 返回 false");

                var fx = GetFxController(root);
                if (fx == null)
                {
                    failures.Add("构建后 FX 控制器为空");
                }
                else
                {
                    var pullLayer = fx.layers.FirstOrDefault(l => l.name != null && l.name.Contains("Tug/Pull"));
                    if (pullLayer == null)
                    {
                        failures.Add("缺少 Tug/Pull 层");
                    }
                    else
                    {
                        var states = pullLayer.stateMachine.states.Select(s => s.state).ToArray();
                        var latchedState = states.FirstOrDefault(s => s.name == "Latched");
                        if (latchedState == null)
                        {
                            failures.Add("Tug/Pull 层缺少 Latched 状态");
                        }
                        else if (latchedState.motion is BlendTree bt && bt.blendType == BlendTreeType.Simple1D)
                        {
                            sb.AppendLine("Latched 1D BlendTree param=" + bt.blendParameter);
                        }
                        else
                        {
                            failures.Add("Tug/Pull Latched 应保持纯粹 1D BlendTree，不受轮盘影响");
                        }

                        if (!states.Any(s => s.name == "InternalDrag"))
                        {
                            failures.Add("Tug/Pull 层缺少 InternalDrag 状态");
                        }

                        if (!states.Any(s => s.name == "ManualPose"))
                        {
                            failures.Add("Tug/Pull 层缺少 ManualPose 状态");
                        }
                    }

                    var resetLayer = fx.layers.FirstOrDefault(l => l.name != null && l.name.Contains("ManualReset"));
                    if (resetLayer == null)
                    {
                        failures.Add("缺少 Tug/ManualReset 复位层");
                    }

                    var fitLayer = fx.layers.FirstOrDefault(l => l.name != null && l.name.Contains("PlugFit"));
                    if (fitLayer == null)
                    {
                        failures.Add("缺少 Tug/PlugFit 层");
                    }
                    else if (fitLayer.blendingMode != AnimatorLayerBlendingMode.Override)
                    {
                        failures.Add("Tug/PlugFit 层的 blendingMode 必须为 Override（不能使用 Additive）");
                    }

                    var hasToggleParam = fx.parameters.Any(p => p.name == ToggleParam);
                    var hasWheelParam = fx.parameters.Any(p => p.name == WheelParam);
                    if (!hasToggleParam) failures.Add("FX 全局参数中找不到 " + ToggleParam);
                    if (!hasWheelParam) failures.Add("FX 全局参数中找不到 " + WheelParam);

                    var hasWrapCurve = HasBlendShapeCurve(fx, WrapShapeName);
                    var hasFixCurve = HasBlendShapeCurve(fx, FixShapeName);
                    sb.AppendLine($"curves: wrap={hasWrapCurve}, fix={hasFixCurve}");
                    if (!hasWrapCurve) failures.Add("FX 中找不到口径形态键曲线 " + WrapShapeName);
                    if (!hasFixCurve) failures.Add("FX 中找不到联动形态键曲线 " + FixShapeName);
                }

                // 关键断言：Modular Avatar / VRCFury 合并后的菜单必须包含总开关 Toggle + 有效 subParameters[0] 的 RadialPuppet
                var allControls = FindAllControls(descriptor.expressionsMenu).ToList();
                var toggleControls = allControls
                    .Where(c => c != null && c.type == VRCExpressionsMenu.Control.ControlType.Toggle &&
                                c.parameter != null && c.parameter.name == ToggleParam)
                    .ToList();
                var radialControls = allControls
                    .Where(c => c != null && c.type == VRCExpressionsMenu.Control.ControlType.RadialPuppet &&
                                c.subParameters != null && c.subParameters.Any(sp => sp != null && sp.name == WheelParam))
                    .ToList();

                var manualRadialControls = allControls
                    .Where(c => c != null && c.type == VRCExpressionsMenu.Control.ControlType.RadialPuppet &&
                                c.subParameters != null && c.subParameters.Any(sp => sp != null && sp.name == ManualParam))
                    .ToList();
                var resetButtonControls = allControls
                    .Where(c => c != null && c.type == VRCExpressionsMenu.Control.ControlType.Button &&
                                c.parameter != null && c.parameter.name == ManualResetParam)
                    .ToList();

                sb.AppendLine($"menuControls: toggle={toggleControls.Count}, radial={radialControls.Count}, manualRadial={manualRadialControls.Count}, resetBtn={resetButtonControls.Count}");
                if (manualRadialControls.Count == 0)
                {
                    failures.Add("构建后表达式菜单中未找到手动拉扯 RadialPuppet 控件（" + ManualParam + "）");
                }
                if (resetButtonControls.Count == 0)
                {
                    failures.Add("构建后表达式菜单中未找到拉扯复位 Button 控件（" + ManualResetParam + "）");
                }

                // 图标非空回归：确保内置 5 枚 SVG 导出 PNG 图标均正确绑定到菜单控件
                foreach (var c in toggleControls.Concat(radialControls).Concat(manualRadialControls).Concat(resetButtonControls))
                {
                    if (c.icon == null)
                    {
                        failures.Add("菜单控件缺少图标：" + c.name);
                    }
                }
                if (toggleControls.Count == 0)
                {
                    failures.Add("构建后表达式菜单中未找到总开关 Toggle（" + ToggleParam + "）");
                }

                if (radialControls.Count == 0)
                {
                    failures.Add("构建后表达式菜单中未找到 Plug 粗细适配 RadialPuppet 控件（" + WheelParam + "）");
                }
                else
                {
                    foreach (var ctrl in radialControls)
                    {
                        if (ctrl.subParameters == null || ctrl.subParameters.Length < 1 || string.IsNullOrEmpty(ctrl.subParameters[0]?.name))
                        {
                            failures.Add("RadialPuppet 缺少 subParameters[0]（会导致 Gesture Manager 越界崩溃与真机失效）");
                        }
                    }
                }

                var hasExprToggle = descriptor.expressionParameters != null &&
                                    descriptor.expressionParameters.parameters != null &&
                                    descriptor.expressionParameters.parameters.Any(p => p != null && p.name == ToggleParam);
                var hasExprWheel = descriptor.expressionParameters != null &&
                                   descriptor.expressionParameters.parameters != null &&
                                   descriptor.expressionParameters.parameters.Any(p => p != null && p.name == WheelParam);
                sb.AppendLine($"expressionParams: toggle={hasExprToggle}, wheel={hasExprWheel}");
                if (!hasExprToggle) failures.Add("VRCExpressionParameters 中未合并总开关参数 " + ToggleParam);
                if (!hasExprWheel) failures.Add("VRCExpressionParameters 中未合并粗细轮盘参数 " + WheelParam);
            }
            catch (Exception e)
            {
                failures.Add("异常：" + e.GetType().Name + ": " + e.Message);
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

        private static IEnumerable<VRCExpressionsMenu.Control> FindAllControls(VRCExpressionsMenu root)
        {
            var visited = new HashSet<VRCExpressionsMenu>();
            var stack = new Stack<VRCExpressionsMenu>();
            if (root != null) stack.Push(root);

            while (stack.Count > 0)
            {
                var menu = stack.Pop();
                if (menu == null || !visited.Add(menu) || menu.controls == null) continue;
                foreach (var c in menu.controls)
                {
                    if (c == null) continue;
                    yield return c;
                    if (c.type == VRCExpressionsMenu.Control.ControlType.SubMenu && c.subMenu != null)
                    {
                        stack.Push(c.subMenu);
                    }
                }
            }
        }

        private static bool HasBlendShapeCurve(AnimatorController fx, string shapeName)
        {
            var target = "blendShape." + shapeName;
            foreach (var layer in fx.layers)
            {
                if (layer.stateMachine == null) continue;
                foreach (var st in layer.stateMachine.states)
                {
                    if (MotionContainsProperty(st.state.motion, target)) return true;
                }
            }
            return false;
        }

        private static bool MotionContainsProperty(Motion m, string prop)
        {
            if (m is AnimationClip clip)
            {
                return AnimationUtility.GetCurveBindings(clip).Any(b => b.propertyName == prop);
            }
            if (m is BlendTree tree)
            {
                return tree.children.Any(ch => MotionContainsProperty(ch.motion, prop));
            }
            return false;
        }

        private static void BuildExpressions(VRCAvatarDescriptor descriptor)
        {
            var prms = ScriptableObject.CreateInstance<VRCExpressionParameters>();
            prms.parameters = new VRCExpressionParameters.Parameter[0];
            descriptor.expressionParameters = prms;
            descriptor.expressionsMenu = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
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
            var layer = descriptor.baseAnimationLayers.FirstOrDefault(l => l.type == VRCAvatarDescriptor.AnimLayerType.FX);
            return layer.animatorController as AnimatorController;
        }

        private static Mesh BuildGridMeshWithBlendShapes(int n, float half)
        {
            var vertices = new Vector3[(n + 1) * (n + 1)];
            var normals = new Vector3[vertices.Length];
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
                    uvs[i] = new Vector2(u, v);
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

            var mesh = new Mesh { name = "WrapTestBody" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);

            var delta = new Vector3[vertices.Length];
            for (var i = 0; i < delta.Length; i++) delta[i] = new Vector3(0f, 0f, 0.005f);
            mesh.AddBlendShapeFrame(WrapShapeName, 100f, delta, null, null);
            mesh.AddBlendShapeFrame(FixShapeName, 100f, delta, null, null);
            return mesh;
        }

        private static Texture2D CreateRadialMask(int size, float innerRadius)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, true) { name = "WrapTestMask" };
            var pixels = new Color[size * size];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var u = (x + 0.5f) / size - 0.5f;
                    var v = (y + 0.5f) / size - 0.5f;
                    var r = Mathf.Sqrt(u * u + v * v) * 2f;
                    var t = Mathf.Clamp01((r - innerRadius) / 0.25f);
                    var w = 1f - t * t * (3f - 2f * t);
                    pixels[y * size + x] = new Color(w, w, w, 1f);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply(false, false);
            return tex;
        }
    }
}
