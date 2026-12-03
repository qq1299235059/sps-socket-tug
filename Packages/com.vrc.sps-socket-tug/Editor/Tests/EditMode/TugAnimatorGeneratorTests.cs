using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Vrc.SpsSocketTug.Editor.Core;
using Vrc.SpsSocketTug.Editor.VrcFuryInterop;

namespace Vrc.SpsSocketTug.Editor.Tests.EditMode
{
    /// <summary>
    /// FX 状态机生成器测试：
    /// 验证三态迟滞锁存（Idle / Latched / SnapBounce）、防未插先吸的进入条件、
    /// 以及三种绑定载体（材质属性 / 形态键 / 骨骼）的曲线是否正确写入。
    /// </summary>
    public class TugAnimatorGeneratorTests
    {
        private GameObject _avatarRoot;
        private GameObject _body;
        private SkinnedMeshRenderer _renderer;

        [SetUp]
        public void SetUp()
        {
            _avatarRoot = new GameObject("TestAvatar");
            _body = new GameObject("Body");
            _body.transform.SetParent(_avatarRoot.transform, false);
            _renderer = _body.AddComponent<SkinnedMeshRenderer>();
            _renderer.sharedMesh = new Mesh { name = "TestBodyMesh" };
        }

        [TearDown]
        public void TearDown()
        {
            if (_avatarRoot != null) Object.DestroyImmediate(_avatarRoot);
        }

        private SpsTugInstance CreateInstance(SpsTugTargetKind kind, out AnimatorController controller)
        {
            controller = TugAnimatorGenerator.CreateController("TestController");
            return new SpsTugInstance
            {
                Id = "01",
                AvatarRoot = _avatarRoot,
                Renderer = _renderer,
                Controller = new AnimatorControllerHolder { Controller = controller, Name = controller.name },
                Binding = new SpsTugAnimBinding
                {
                    Kind = kind,
                    Renderer = _renderer,
                    BlendShapeName = "SPS_Tug_Auto_Pull_01",
                    BlendShapePushInName = "SPS_Tug_Auto_PushIn_01",
                    DriverBone = kind == SpsTugTargetKind.BoneTransform ? _body.transform : null,
                    MaxPullDistance = 0.045f,
                    PullStartDepth = -0.015f,
                    LatchEnterDepth = -0.03f,
                    SnapBackDuration = 0.12f,
                    SnapOvershoot = 0.35f
                }
            };
        }

        [Test]
        public void Controller_HasThreeParameters()
        {
            var controller = TugAnimatorGenerator.CreateController("Params");
            var names = controller.parameters.Select(p => p.name).ToArray();
            CollectionAssert.Contains(names, SpsTugConstants.ParamDepth);
            CollectionAssert.Contains(names, SpsTugConstants.ParamPlugRadius);
            CollectionAssert.Contains(names, SpsTugConstants.ParamVelocity);
        }

        [Test]
        public void BlendShapeBinding_ProducesSingleLayerWithLatchStates()
        {
            var instance = CreateInstance(SpsTugTargetKind.BlendShape, out var controller);
            TugAnimatorGenerator.Build(controller, instance);

            Assert.AreEqual(1, controller.layers.Length, "路径 B 不需要 Dynamic 层");
            var layer = controller.layers[0];
            Assert.AreEqual("Tug/Pull", layer.name);

            var states = layer.stateMachine.states.Select(s => s.state).ToArray();
            CollectionAssert.AreEquivalent(
                new[] { "Idle", "Latched", "SnapBounce" },
                states.Select(s => s.name).ToArray());

            var idle = states.First(s => s.name == "Idle");
            var latched = states.First(s => s.name == "Latched");
            var snap = states.First(s => s.name == "SnapBounce");

            Assert.AreSame(idle, layer.stateMachine.defaultState, "默认状态必须是未激活的 Idle");

            var enter = idle.transitions.FirstOrDefault(t => t.destinationState == latched);
            Assert.IsNotNull(enter, "Idle 必须有到 Latched 的转换");
            var condition = enter.conditions.First();
            Assert.AreEqual(AnimatorConditionMode.Less, condition.mode);
            Assert.AreEqual(-0.03f, condition.threshold, 1e-5f,
                "只有深度小于 latchEnterDepth 才允许上锁（防未插先吸）");

            var escape = latched.transitions.FirstOrDefault(t => t.destinationState == snap);
            Assert.IsNotNull(escape, "超过最大拉出距离必须进入回弹态");
            Assert.AreEqual(AnimatorConditionMode.Greater, escape.conditions.First().mode);

            var tree = latched.motion as BlendTree;
            Assert.IsNotNull(tree, "Latched 必须是 1D BlendTree");
            Assert.AreEqual(BlendTreeType.Simple1D, tree.blendType);
            Assert.AreEqual(SpsTugConstants.ParamDepth, tree.blendParameter);
            Assert.AreEqual(2, tree.children.Length);

            var idleClip = idle.motion as AnimationClip;
            Assert.IsNotNull(idleClip);
            var idleBindings = AnimationUtility.GetCurveBindings(idleClip);
            Assert.IsTrue(idleBindings.Any(b => b.propertyName == "blendShape." + instance.Binding.BlendShapeName),
                "Idle 应把拉出形态键归零");
            Assert.IsTrue(idleBindings.Any(b => b.propertyName == "blendShape." + instance.Binding.BlendShapePushInName),
                "Idle 应把回弹形态键归零");

            var snapClip = snap.motion as AnimationClip;
            Assert.IsNotNull(snapClip);
            var pullCurve = AnimationUtility.GetEditorCurve(snapClip,
                UnityEditor.EditorCurveBinding.FloatCurve(instance.Binding.RendererPath, typeof(SkinnedMeshRenderer),
                    "blendShape." + instance.Binding.BlendShapeName));
            Assert.IsNotNull(pullCurve, "回弹动画必须写入拉出形态键");
            Assert.GreaterOrEqual(pullCurve.keys.Length, 2);
            Assert.AreEqual(100f, pullCurve.keys[0].value, 1e-3f, "回弹首帧应保持满拉伸");
            Assert.AreEqual(0f, pullCurve.keys[pullCurve.keys.Length - 1].value, 1e-3f);

            var pushCurve = AnimationUtility.GetEditorCurve(snapClip,
                UnityEditor.EditorCurveBinding.FloatCurve(instance.Binding.RendererPath, typeof(SkinnedMeshRenderer),
                    "blendShape." + instance.Binding.BlendShapePushInName));
            Assert.IsNotNull(pushCurve, "回弹动画必须包含向内的过冲形态键");
            Assert.Greater(pushCurve.keys.Max(k => k.value), 0f, "过冲曲线必须有正向峰值（内陷）");
        }

        [Test]
        public void MaterialBinding_ProducesPullAndDynamicLayers()
        {
            var instance = CreateInstance(SpsTugTargetKind.MaterialProperties, out var controller);
            TugAnimatorGenerator.Build(controller, instance);

            Assert.AreEqual(2, controller.layers.Length, "路径 A 需要 Pull + Dynamic 两层");
            Assert.AreEqual("Tug/Pull", controller.layers[0].name);
            Assert.AreEqual("Tug/Dynamic", controller.layers[1].name);

            var idle = controller.layers[0].stateMachine.states.Select(s => s.state).First(s => s.name == "Idle");
            var idleClip = idle.motion as AnimationClip;
            var bindings = AnimationUtility.GetCurveBindings(idleClip).Select(b => b.propertyName).ToArray();
            Assert.Contains("material." + SpsTugConstants.PropPullLatch, bindings);
            Assert.Contains("material." + SpsTugConstants.PropDepth, bindings);

            var dynamicTree = controller.layers[1].stateMachine.states.Select(s => s.state).First().motion as BlendTree;
            Assert.IsNotNull(dynamicTree);
            Assert.AreEqual(BlendTreeType.FreeformCartesian2D, dynamicTree.blendType);
            Assert.AreEqual(SpsTugConstants.ParamPlugRadius, dynamicTree.blendParameter);
            Assert.AreEqual(SpsTugConstants.ParamVelocity, dynamicTree.blendParameterY);
            Assert.AreEqual(4, dynamicTree.children.Length, "2D 双线性需要 4 个角点");
        }

        [Test]
        public void BoneBinding_WritesLocalPositionCurve()
        {
            var instance = CreateInstance(SpsTugTargetKind.BoneTransform, out var controller);
            TugAnimatorGenerator.Build(controller, instance);

            var layer = controller.layers[0];
            var latched = layer.stateMachine.states.Select(s => s.state).First(s => s.name == "Latched");
            var tree = latched.motion as BlendTree;
            Assert.IsNotNull(tree);

            var endClip = tree.children[1].motion as AnimationClip;
            Assert.IsNotNull(endClip);
            var binding = UnityEditor.EditorCurveBinding.FloatCurve(instance.Binding.DriverBonePath, typeof(Transform), "m_LocalPosition.z");
            var curve = AnimationUtility.GetEditorCurve(endClip, binding);
            Assert.IsNotNull(curve, "路径 C 必须驱动 Driver 骨骼的 localPosition.z");
            Assert.AreEqual(instance.Binding.MaxPullDistance, curve.keys[0].value, 1e-4f);
        }

        [Test]
        public void BoneBinding_WithTilt_AddsTwoCartesianLayers()
        {
            var instance = CreateInstance(SpsTugTargetKind.BoneTransform, out var controller);
            instance.Binding.TiltEnabled = true;
            instance.Binding.TiltMaxAngle = 18f;
            instance.Binding.TiltUpParam = "ProxUp";
            instance.Binding.TiltDownParam = "ProxDown";
            instance.Binding.TiltLeftParam = "ProxLeft";
            instance.Binding.TiltRightParam = "ProxRight";

            TugAnimatorGenerator.Build(controller, instance);

            var names = controller.layers.Select(l => l.name).ToArray();
            CollectionAssert.Contains(names, "Tug/TiltPitch");
            CollectionAssert.Contains(names, "Tug/TiltYaw");

            var paramNames = controller.parameters.Select(p => p.name).ToArray();
            CollectionAssert.Contains(paramNames, "ProxUp");
            CollectionAssert.Contains(paramNames, "ProxDown");

            var pitch = controller.layers.First(l => l.name == "Tug/TiltPitch");
            var tree = pitch.stateMachine.states.Select(s => s.state).First().motion as BlendTree;
            Assert.IsNotNull(tree);
            Assert.AreEqual(BlendTreeType.FreeformCartesian2D, tree.blendType);
            Assert.AreEqual("ProxDown", tree.blendParameter);
            Assert.AreEqual("ProxUp", tree.blendParameterY);
            Assert.AreEqual(4, tree.children.Length);

            // 角点 (Down=1, Up=0) 应写入 +maxAngle 的俯仰
            var clip = tree.children[1].motion as AnimationClip;
            Assert.IsNotNull(clip);
            var curve = AnimationUtility.GetEditorCurve(clip,
                EditorCurveBinding.FloatCurve(string.Empty, typeof(Transform), "m_LocalEulerAngles.x"));
            Assert.IsNotNull(curve, "俯仰层必须写 m_LocalEulerAngles.x");
            Assert.AreEqual(18f, curve.keys[0].value, 1e-3f);
        }

        [Test]
        public void BoneBinding_SnapTransitionIsInstant()
        {
            var instance = CreateInstance(SpsTugTargetKind.BoneTransform, out var controller);
            TugAnimatorGenerator.Build(controller, instance);

            var states = controller.layers[0].stateMachine.states.Select(s => s.state).ToArray();
            var latched = states.First(s => s.name == "Latched");
            var snap = states.First(s => s.name == "SnapBounce");
            var transition = latched.transitions.First(t => t.destinationState == snap);
            Assert.AreEqual(0f, transition.duration, 1e-5f,
                "路径 C 的脱钩必须为 0 秒瞬断，交给 VRCPhysBone 产生弹簧过冲");
        }

        [Test]
        public void ExtraBlendShape_ScaleWithPull_RespectsTriggerAndFullThresholds()
        {
            var instance = CreateInstance(SpsTugTargetKind.BlendShape, out var controller);
            // PullStartDepth = -0.015m, MaxPullDistance = +0.045m => total span = 60mm
            // 设定：拉出 10mm 触发，拉出 20mm 达到最大 75%
            instance.BlendShapeSettings = new SpsTugBlendShapeSettings
            {
                extraBlendShapes = new System.Collections.Generic.List<SpsTugExtraBlendShape>
                {
                    new SpsTugExtraBlendShape
                    {
                        blendShapeName = "Lip_Pucker_Test",
                        targetWeight = 75f,
                        scaleWithPull = true,
                        triggerPullDistance = 0.010f,
                        fullPullDistance = 0.020f,
                        holdDuringSnapBack = false
                    }
                }
            };

            TugAnimatorGenerator.Build(controller, instance);

            var states = controller.layers[0].stateMachine.states.Select(s => s.state).ToArray();
            var latched = states.First(s => s.name == "Latched");
            var snap = states.First(s => s.name == "SnapBounce");

            var tree = latched.motion as BlendTree;
            Assert.IsNotNull(tree);
            // 应有 4 个分段断点：start(-0.015), start+10mm(-0.005), start+20mm(+0.005), end(+0.045)
            Assert.AreEqual(4, tree.children.Length, "应生成 4 个精确分段断点");

            var binding = EditorCurveBinding.FloatCurve(instance.Binding.RendererPath, typeof(SkinnedMeshRenderer), "blendShape.Lip_Pucker_Test");
            float WeightAtChild(int idx)
            {
                var clip = tree.children[idx].motion as AnimationClip;
                var curve = AnimationUtility.GetEditorCurve(clip, binding);
                Assert.IsNotNull(curve);
                return curve.keys[0].value;
            }

            Assert.AreEqual(-0.015f, tree.children[0].threshold, 1e-4f);
            Assert.AreEqual(-0.005f, tree.children[1].threshold, 1e-4f);
            Assert.AreEqual(0.005f, tree.children[2].threshold, 1e-4f);
            Assert.AreEqual(0.045f, tree.children[3].threshold, 1e-4f);

            Assert.AreEqual(0f, WeightAtChild(0), 1e-3f, "0mm 处应为 0%");
            Assert.AreEqual(0f, WeightAtChild(1), 1e-3f, "10mm 触发点处仍为 0%");
            Assert.AreEqual(75f, WeightAtChild(2), 1e-3f, "20mm 满值点处达到 75%");
            Assert.AreEqual(75f, WeightAtChild(3), 1e-3f, "60mm 极限处保持 75%");

            var snapClip = snap.motion as AnimationClip;
            var snapCurve = AnimationUtility.GetEditorCurve(snapClip, binding);
            Assert.IsNotNull(snapCurve);
            Assert.AreEqual(75f, snapCurve.keys[0].value, 1e-3f, "回弹首帧保持满权重");
            Assert.AreEqual(0f, snapCurve.keys[snapCurve.keys.Length - 1].value, 1e-3f, "回弹结束归零");
        }

        [Test]
        public void SystemToggleAndPureBlendShapeWheel_DoNotAlterPullLayer()
        {
            var instance = CreateInstance(SpsTugTargetKind.BlendShape, out var controller);
            instance.BlendShapeSettings = new SpsTugBlendShapeSettings
            {
                enableSystemToggle = true,
                systemToggleParameter = "SPS_Tug_Enable",
                systemToggleDefaultOn = true,
                enableWrapWheel = true,
                wrapWheelParameter = "SPS_Tug_PlugFit",
                wrapWheelDefaultValue = 0.5f,
                wrapWheelMaxWeight = 90f,
                preTugBlendShapeName = "Mouth_Open_Fit"
            };

            TugAnimatorGenerator.Build(controller, instance);

            // 1. 参数齐全且默认值正确
            var toggleParam = controller.parameters.FirstOrDefault(p => p.name == "SPS_Tug_Enable");
            var wheelParam = controller.parameters.FirstOrDefault(p => p.name == "SPS_Tug_PlugFit");
            Assert.IsNotNull(toggleParam);
            Assert.AreEqual(AnimatorControllerParameterType.Bool, toggleParam.type);
            Assert.IsTrue(toggleParam.defaultBool);
            Assert.IsNotNull(wheelParam);
            Assert.AreEqual(0.5f, wheelParam.defaultFloat, 1e-4f);

            // 2. Tug/Pull 受总开关门控，且保持纯粹的 1D Depth BlendTree（不受轮盘干涉）
            var pullLayer = controller.layers.First(l => l.name == "Tug/Pull");
            var pullStates = pullLayer.stateMachine.states.Select(s => s.state).ToArray();
            var idle = pullStates.First(s => s.name == "Idle");
            var latched = pullStates.First(s => s.name == "Latched");
            var enter = idle.transitions.First(t => t.destinationState == latched);
            Assert.IsTrue(enter.conditions.Any(c => c.parameter == "SPS_Tug_Enable" && c.mode == AnimatorConditionMode.If));
            Assert.IsTrue(latched.transitions.Any(t => t.destinationState == idle && t.conditions.Any(c => c.parameter == "SPS_Tug_Enable" && c.mode == AnimatorConditionMode.IfNot)));

            var latchedTree = latched.motion as BlendTree;
            Assert.IsNotNull(latchedTree);
            Assert.AreEqual(BlendTreeType.Simple1D, latchedTree.blendType, "轮盘不应篡改 Tug/Pull 为 2D 混合树");
            Assert.AreEqual(SpsTugConstants.ParamDepth, latchedTree.blendParameter);

            // 3. Tug/PlugFit 必须是纯粹单状态 Override 层（仅 0~100% 驱动单个目标形态键，无额外转换）
            var fitLayer = controller.layers.FirstOrDefault(l => l.name == "Tug/PlugFit");
            Assert.IsNotNull(fitLayer, "缺少 Tug/PlugFit 层");
            Assert.AreEqual(AnimatorLayerBlendingMode.Override, fitLayer.blendingMode, "必须使用 Override 层驱动形态键");
            Assert.AreEqual(1, fitLayer.stateMachine.states.Length, "纯形态键轮盘应仅包含单个 WheelActive 状态");
            var active = fitLayer.stateMachine.defaultState;
            Assert.AreEqual(0, active.transitions.Length, "纯形态键轮盘不应绑定任何多余状态转换");
            var fitTree = active.motion as BlendTree;
            Assert.IsNotNull(fitTree);
            Assert.AreEqual("SPS_Tug_PlugFit", fitTree.blendParameter);
            Assert.AreEqual(2, fitTree.children.Length);
        }

        [Test]
        public void IndependentReleaseDepth_TriggersSnapBounceAtReleaseDepthNotMaxPull()
        {
            var instance = CreateInstance(SpsTugTargetKind.BlendShape, out var controller);
            instance.Binding.MaxPullDistance = 0.060f;
            instance.Binding.PullStartDepth = -0.015f;
            instance.Binding.ReleaseDepth = 0.018f; // 用户将红色极限环调近至 +18mm

            TugAnimatorGenerator.Build(controller, instance);

            var states = controller.layers[0].stateMachine.states.Select(s => s.state).ToArray();
            var latched = states.First(s => s.name == "Latched");
            var snap = states.First(s => s.name == "SnapBounce");

            var escape = latched.transitions.First(t => t.destinationState == snap);
            Assert.AreEqual(0.018f, escape.conditions.First().threshold, 1e-5f,
                "Latched -> SnapBounce 必须严格在独立 ReleaseDepth (+18mm) 触发，而不是 MaxPullDistance (+60mm)");

            var tree = latched.motion as BlendTree;
            Assert.IsNotNull(tree);
            Assert.AreEqual(0.018f, tree.children[tree.children.Length - 1].threshold, 1e-5f,
                "Latched BlendTree 满拉终点应与 ReleaseDepth 严格一致，消除满拉不回弹死区");
        }
    }
}
