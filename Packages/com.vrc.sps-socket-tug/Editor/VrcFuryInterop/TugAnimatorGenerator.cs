using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.VrcFuryInterop
{
    /// <summary>
    /// 程序化生成 FX 状态机：
    ///  - Layer 0「Tug/Pull」：三态迟滞锁存（Idle -> Latched -> SnapBounce -> Idle），
    ///    负责驱动具体载体的形变（材质 Float / 形态键权重 / 骨骼位移）。
    ///  - Layer 1「Tug/Dynamic」（仅路径 A）：把 Plug 实时半径与轴向速度透传进材质属性，
    ///    让 GPU 着色器实现按粗细自适应的唇缘收口与速度附加牵引。
    /// 该生成器完全不知道背后是 GPU 细分还是形态键，只读取 SpsTugAnimBinding。
    /// </summary>
    internal static class TugAnimatorGenerator
    {
        public static AnimatorController CreateController(string name)
        {
            var controller = new AnimatorController { name = name };

            controller.AddParameter(new AnimatorControllerParameter
            {
                name = SpsTugConstants.ParamDepth,
                type = AnimatorControllerParameterType.Float,
                defaultFloat = 1f
            });
            controller.AddParameter(new AnimatorControllerParameter
            {
                name = SpsTugConstants.ParamPlugRadius,
                type = AnimatorControllerParameterType.Float,
                defaultFloat = 0.02f
            });
            controller.AddParameter(new AnimatorControllerParameter
            {
                name = SpsTugConstants.ParamVelocity,
                type = AnimatorControllerParameterType.Float,
                defaultFloat = 0f
            });

            return controller;
        }

        public static void Build(AnimatorController controller, SpsTugInstance inst)
        {
            var binding = inst.Binding;
            if (binding == null)
            {
                throw new InvalidOperationException("SpsTugAnimBinding has not been filled by the backend yet.");
            }

            var avatarRoot = inst.AvatarRoot;

            binding.RendererPath = binding.Renderer != null
                ? AnimationUtility.CalculateTransformPath(binding.Renderer.transform, avatarRoot.transform)
                : null;
            if (binding.DriverBone != null)
            {
                binding.DriverBonePath = AnimationUtility.CalculateTransformPath(binding.DriverBone, avatarRoot.transform);
            }

            BuildPullLayer(controller, inst);
            if (binding.Kind == SpsTugTargetKind.MaterialProperties)
            {
                BuildDynamicLayer(controller, inst, binding);
            }

            if (binding.Kind == SpsTugTargetKind.BoneTransform && binding.TiltEnabled)
            {
                BuildTiltLayers(controller, binding);
            }

            BuildPlugFitLayer(controller, inst);
        }

        private static bool TryGetSystemToggleParam(AnimatorController controller, SpsTugInstance inst, out string paramName)
        {
            var bs = inst != null ? inst.BlendShapeSettings : null;
            if (bs != null && bs.enableSystemToggle && !string.IsNullOrEmpty(bs.systemToggleParameter))
            {
                paramName = bs.systemToggleParameter;
                EnsureBoolParameter(controller, paramName, bs.systemToggleDefaultOn);
                return true;
            }

            paramName = null;
            return false;
        }

        private static bool TryGetPlugFitWheelParam(AnimatorController controller, SpsTugInstance inst, out string paramName)
        {
            var bs = inst != null ? inst.BlendShapeSettings : null;
            if (bs != null && bs.enableWrapWheel && !string.IsNullOrEmpty(bs.wrapWheelParameter))
            {
                paramName = bs.wrapWheelParameter;
                EnsureFloatParameter(controller, paramName, Mathf.Clamp01(bs.wrapWheelDefaultValue));
                return true;
            }

            paramName = null;
            return false;
        }

        // ------------------------------------------------------------------
        // Plug 粗细适配 / 口径形态键层（标准 Override 层，彻底修复 Additive 对形态键无效的问题）
        // ------------------------------------------------------------------
        private static void BuildPlugFitLayer(AnimatorController controller, SpsTugInstance inst)
        {
            var bs = inst.BlendShapeSettings;
            if (bs == null || string.IsNullOrEmpty(bs.preTugBlendShapeName)) return;

            var useWheel = TryGetPlugFitWheelParam(controller, inst, out var wheelParam);
            var useAutoOpen = bs.enablePreTugBlendShape;
            if (!useWheel && !useAutoOpen) return;

            var renderer = ResolvePreTugRenderer(inst, bs);
            if (renderer == null) return;

            var hasToggle = TryGetSystemToggleParam(controller, inst, out var toggleParam);
            var path = AnimationUtility.CalculateTransformPath(renderer.transform, inst.AvatarRoot.transform);
            var binding = inst.Binding;

            var sm = new AnimatorStateMachine { name = "Tug/PlugFit StateMachine" };
            var layer = new AnimatorControllerLayer
            {
                name = "Tug/PlugFit",
                stateMachine = sm,
                defaultWeight = 1f,
                blendingMode = AnimatorLayerBlendingMode.Override
            };
            controller.AddLayer(layer);

            var idleClip = NewClip("Tug_PlugFit_0", 1f / 60f);
            SetBlendShapeWeight(idleClip, path, bs.preTugBlendShapeName, 0f, 1f / 60f);

            Motion BuildOpenMotion()
            {
                if (useWheel)
                {
                    var clipLow = NewClip("Tug_PlugFit_Min", 1f / 60f);
                    var clipHigh = NewClip("Tug_PlugFit_Max", 1f / 60f);
                    SetBlendShapeWeight(clipLow, path, bs.preTugBlendShapeName, 0f, 1f / 60f);
                    SetBlendShapeWeight(clipHigh, path, bs.preTugBlendShapeName,
                        Mathf.Clamp(bs.wrapWheelMaxWeight, 0f, 100f), 1f / 60f);

                    var tree = new BlendTree
                    {
                        name = "Tug_PlugFitTree",
                        blendType = BlendTreeType.Simple1D,
                        blendParameter = wheelParam,
                        useAutomaticThresholds = false
                    };
                    tree.AddChild(clipLow, 0f);
                    tree.AddChild(clipHigh, 1f);
                    return tree;
                }

                var fixedClip = NewClip("Tug_PlugFit_Fixed", 1f / 60f);
                SetBlendShapeWeight(fixedClip, path, bs.preTugBlendShapeName,
                    Mathf.Clamp(bs.preTugTargetWeight, 0f, 100f), 1f / 60f);
                return fixedClip;
            }

            if (!useAutoOpen)
            {
                // 纯手动实时轮盘模式：游戏内/Gesture Manager 转动轮盘立即实时调整口径形态键
                var activeState = sm.AddState("WheelActive", new Vector3(240, 120, 0));
                activeState.motion = BuildOpenMotion();
                activeState.writeDefaultValues = true;
                sm.defaultState = activeState;

                if (hasToggle)
                {
                    var offState = sm.AddState("Disabled", new Vector3(240, 220, 0));
                    offState.motion = idleClip;
                    offState.writeDefaultValues = true;

                    var toOff = activeState.AddTransition(offState);
                    toOff.hasExitTime = false;
                    toOff.duration = 0.05f;
                    toOff.AddCondition(AnimatorConditionMode.IfNot, 0f, toggleParam);

                    var toOn = offState.AddTransition(activeState);
                    toOn.hasExitTime = false;
                    toOn.duration = 0.05f;
                    toOn.AddCondition(AnimatorConditionMode.If, 0f, toggleParam);
                }

                return;
            }

            // 插入/拔出自动张开模式（若同时开启轮盘，则张开幅度由轮盘实时决定，平时归零）
            var idleState = sm.AddState("Idle", new Vector3(220, 40, 0));
            idleState.motion = idleClip;
            idleState.writeDefaultValues = true;

            var latchedState = sm.AddState("Latched", new Vector3(220, 130, 0));
            latchedState.motion = idleClip;
            latchedState.writeDefaultValues = true;

            var openState = sm.AddState("Open", new Vector3(440, 130, 0));
            openState.motion = BuildOpenMotion();
            openState.writeDefaultValues = true;

            sm.defaultState = idleState;

            var enter = idleState.AddTransition(latchedState);
            enter.hasExitTime = false;
            enter.duration = 0.04f;
            enter.AddCondition(AnimatorConditionMode.Less, binding.LatchEnterDepth, SpsTugConstants.ParamDepth);
            if (hasToggle) enter.AddCondition(AnimatorConditionMode.If, 0f, toggleParam);

            var toOpen = latchedState.AddTransition(openState);
            toOpen.hasExitTime = false;
            toOpen.duration = Mathf.Clamp(bs.preTugBlendDuration, 0f, 0.5f);
            toOpen.AddCondition(AnimatorConditionMode.Greater, bs.preTugLeadDepth, SpsTugConstants.ParamDepth);

            var backToLatched = openState.AddTransition(latchedState);
            backToLatched.hasExitTime = false;
            backToLatched.duration = Mathf.Clamp(bs.preTugBlendDuration, 0f, 0.5f);
            backToLatched.AddCondition(AnimatorConditionMode.Less, bs.preTugLeadDepth, SpsTugConstants.ParamDepth);

            var releaseDepth = binding.EffectiveReleaseDepth;
            var release = openState.AddTransition(idleState);
            release.hasExitTime = false;
            release.duration = Mathf.Max(0.04f, binding.SnapBackDuration * 0.5f);
            release.AddCondition(AnimatorConditionMode.Greater, releaseDepth, SpsTugConstants.ParamDepth);

            var unlatch = latchedState.AddTransition(idleState);
            unlatch.hasExitTime = false;
            unlatch.duration = 0.08f;
            unlatch.AddCondition(AnimatorConditionMode.Greater, Mathf.Max(releaseDepth + 0.15f, releaseDepth * 4f), SpsTugConstants.ParamDepth);

            if (hasToggle)
            {
                var offFromLatched = latchedState.AddTransition(idleState);
                offFromLatched.hasExitTime = false;
                offFromLatched.duration = 0.04f;
                offFromLatched.AddCondition(AnimatorConditionMode.IfNot, 0f, toggleParam);

                var offFromOpen = openState.AddTransition(idleState);
                offFromOpen.hasExitTime = false;
                offFromOpen.duration = 0.04f;
                offFromOpen.AddCondition(AnimatorConditionMode.IfNot, 0f, toggleParam);
            }
        }

        private static Renderer ResolvePreTugRenderer(SpsTugInstance inst, Vrc.SpsSocketTug.SpsTugBlendShapeSettings bs)
        {
            return inst.Binding != null && inst.Binding.Renderer != null ? inst.Binding.Renderer : inst.Renderer;
        }

        /// <summary>写一条 blendShape.xxx 权重曲线。</summary>
        private static void SetBlendShapeWeight(AnimationClip clip, string path, string shapeName, float weight, float length)
        {
            if (clip == null || string.IsNullOrEmpty(path) || string.IsNullOrEmpty(shapeName)) return;

            AnimationUtility.SetEditorCurve(clip,
                EditorCurveBinding.FloatCurve(path, typeof(SkinnedMeshRenderer), "blendShape." + shapeName),
                AnimationCurve.Linear(0f, weight, Mathf.Max(1e-4f, length), weight));
        }

        /// <summary>按当前拉出距离（米，相对起拉点）计算单条联动形态键的 0~1 权重因子。</summary>
        internal static float EvaluateExtraPullFactor(SpsTugExtraBlendShape entry, float pullDistance, float totalPullSpan)
        {
            if (entry == null) return 0f;
            var trigger = Mathf.Max(0f, entry.triggerPullDistance);
            var full = Mathf.Max(0f, entry.fullPullDistance);

            // 若两项均为 0，默认跨越整个拉出区间平滑渐变（兼容旧配置）
            if (trigger <= 1e-5f && full <= 1e-5f)
            {
                return totalPullSpan > 1e-5f ? Mathf.Clamp01(pullDistance / totalPullSpan) : 1f;
            }

            if (full <= trigger + 1e-5f)
            {
                return pullDistance >= trigger ? 1f : 0f;
            }

            return Mathf.Clamp01((pullDistance - trigger) / (full - trigger));
        }

        /// <summary>把「拉扯联动形态键」按当前拉出距离精确写入一个 clip（口径形态键由独立 Override 层 Tug/PlugFit 专职驱动）。</summary>
        private static void WriteBlendShapeExtras(
            AnimationClip clip,
            SpsTugInstance inst,
            float wrapFactor,
            float pullDistance,
            float totalPullSpan,
            bool isIdle,
            float length)
        {
            var bs = inst.BlendShapeSettings;
            if (bs == null || clip == null) return;

            var avatarRoot = inst.AvatarRoot;
            var mainRenderer = inst.Binding != null && inst.Binding.Renderer != null ? inst.Binding.Renderer : inst.Renderer;

            if (bs.extraBlendShapes == null) return;

            for (var i = 0; i < bs.extraBlendShapes.Count; i++)
            {
                var entry = bs.extraBlendShapes[i];
                if (entry == null || string.IsNullOrEmpty(entry.blendShapeName)) continue;

                var renderer = entry.renderer != null ? entry.renderer : mainRenderer;
                if (renderer == null) continue;

                var path = AnimationUtility.CalculateTransformPath(renderer.transform, avatarRoot.transform);
                float weightFactor;
                if (isIdle)
                {
                    weightFactor = 0f;
                }
                else if (entry.scaleWithPull)
                {
                    weightFactor = EvaluateExtraPullFactor(entry, pullDistance, totalPullSpan);
                }
                else
                {
                    weightFactor = wrapFactor;
                }

                SetBlendShapeWeight(clip, path, entry.blendShapeName,
                    Mathf.Clamp(entry.targetWeight, 0f, 100f) * weightFactor, length);
            }
        }

        // ------------------------------------------------------------------
        // 路径 C 可选层：四向 Proximity → Driver 骨骼俯仰/偏航
        //  越靠近某侧（Proximity 越大），漏斗就往那一侧倾斜：
        //   · 俯仰 = (Down - Up) × maxAngle  → m_LocalEulerAngles.x
        //   · 偏航 = (Right - Left) × maxAngle → m_LocalEulerAngles.y
        //  两个函数对两个参数都是线性的，因此 2D Freeform Cartesian 的 4 角双线性插值是**精确**的，
        //  不需要在 Animator 里做任何减法运算。
        // ------------------------------------------------------------------
        private static void BuildTiltLayers(AnimatorController controller, SpsTugAnimBinding binding)
        {
            if (string.IsNullOrEmpty(binding.TiltUpParam) || string.IsNullOrEmpty(binding.TiltDownParam) ||
                string.IsNullOrEmpty(binding.TiltLeftParam) || string.IsNullOrEmpty(binding.TiltRightParam))
            {
                return;
            }

            var maxAngle = Mathf.Clamp(binding.TiltMaxAngle, 0f, 60f);
            AddTiltLayer(controller, "Tug/TiltPitch", binding.TiltDownParam, binding.TiltUpParam,
                "m_LocalEulerAngles.x", maxAngle);
            AddTiltLayer(controller, "Tug/TiltYaw", binding.TiltRightParam, binding.TiltLeftParam,
                "m_LocalEulerAngles.y", maxAngle);
        }

        private static void AddTiltLayer(
            AnimatorController controller,
            string layerName,
            string positiveParam,
            string negativeParam,
            string propertyName,
            float maxAngle)
        {
            EnsureParameter(controller, positiveParam);
            EnsureParameter(controller, negativeParam);

            var sm = new AnimatorStateMachine { name = layerName + " StateMachine" };
            var layer = new AnimatorControllerLayer
            {
                name = layerName,
                stateMachine = sm,
                defaultWeight = 1f,
                blendingMode = AnimatorLayerBlendingMode.Override
            };
            controller.AddLayer(layer);

            var tree = new BlendTree
            {
                name = layerName + " Tree",
                blendType = BlendTreeType.FreeformCartesian2D,
                blendParameter = positiveParam,
                blendParameterY = negativeParam,
                useAutomaticThresholds = false
            };

            AddTiltCorner(tree, propertyName, 0f, 0f, 0f);
            AddTiltCorner(tree, propertyName, 1f, 0f, maxAngle);
            AddTiltCorner(tree, propertyName, 0f, 1f, -maxAngle);
            AddTiltCorner(tree, propertyName, 1f, 1f, 0f);

            var state = sm.AddState("Tracking", new Vector3(240, 120, 0));
            state.motion = tree;
            state.writeDefaultValues = true;
            sm.defaultState = state;
        }

        private static void AddTiltCorner(BlendTree tree, string propertyName, float positiveValue, float negativeValue, float angle)
        {
            var clip = new AnimationClip
            {
                name = "Tug_Tilt_" + propertyName.Replace('.', '_') + "_" + positiveValue + "_" + negativeValue,
                legacy = false,
                frameRate = 60f
            };

            AnimationUtility.SetEditorCurve(clip,
                EditorCurveBinding.FloatCurve(string.Empty, typeof(Transform), propertyName),
                AnimationCurve.Linear(0f, angle, 1f / 60f, angle));

            tree.AddChild(clip, new Vector2(positiveValue, negativeValue));
        }

        private static void EnsureParameter(AnimatorController controller, string name)
        {
            EnsureFloatParameter(controller, name, 0f);
        }

        private static void EnsureFloatParameter(AnimatorController controller, string name, float defaultValue)
        {
            if (controller == null || string.IsNullOrEmpty(name)) return;
            foreach (var p in controller.parameters)
            {
                if (p != null && p.name == name) return;
            }

            controller.AddParameter(new AnimatorControllerParameter
            {
                name = name,
                type = AnimatorControllerParameterType.Float,
                defaultFloat = defaultValue
            });
        }

        private static void EnsureBoolParameter(AnimatorController controller, string name, bool defaultValue)
        {
            if (controller == null || string.IsNullOrEmpty(name)) return;
            foreach (var p in controller.parameters)
            {
                if (p != null && p.name == name) return;
            }

            controller.AddParameter(new AnimatorControllerParameter
            {
                name = name,
                type = AnimatorControllerParameterType.Bool,
                defaultBool = defaultValue
            });
        }

        // ------------------------------------------------------------------
        // Layer 0: 迟滞锁存 + 拉出 + 崩开回弹（支持总开关与 Plug 粗细缩放）
        // ------------------------------------------------------------------
        private static void BuildPullLayer(AnimatorController controller, SpsTugInstance inst)
        {
            var binding = inst.Binding;
            var blendSettings = inst.BlendShapeSettings;
            var hasToggle = TryGetSystemToggleParam(controller, inst, out var toggleParam);
            var hasCorrectionShapes = blendSettings != null && blendSettings.extraBlendShapes != null &&
                                      blendSettings.extraBlendShapes.Exists(e => e != null && !string.IsNullOrEmpty(e.blendShapeName) && !e.scaleWithPull);
            var enableWrap = hasCorrectionShapes;

            var sm = new AnimatorStateMachine { name = "Tug/Pull StateMachine" };
            var layer = new AnimatorControllerLayer
            {
                name = "Tug/Pull",
                stateMachine = sm,
                defaultWeight = 1f,
                blendingMode = AnimatorLayerBlendingMode.Override
            };
            controller.AddLayer(layer);

            var idleClip = NewClip("Tug_Idle", 1f / 60f);
            WriteIdlePose(idleClip, binding, inst);

            var snapClip = NewClip("Tug_SnapBounce", Mathf.Max(0.05f, binding.SnapBackDuration));
            WriteSnapPose(snapClip, binding, inst);

            var idleState = sm.AddState("Idle", new Vector3(240, 40, 0));
            idleState.motion = idleClip;
            idleState.writeDefaultValues = true;

            var latchedState = sm.AddState("Latched", new Vector3(240, 120, 0));
            latchedState.motion = BuildLatchedMotion(controller, binding, inst, 0f);
            latchedState.writeDefaultValues = true;

            AnimatorState wrapState = null;
            if (enableWrap)
            {
                wrapState = sm.AddState("Wrap", new Vector3(360, 200, 0));
                wrapState.motion = BuildLatchedMotion(controller, binding, inst, 1f);
                wrapState.writeDefaultValues = true;
            }

            var snapState = sm.AddState("SnapBounce", new Vector3(480, 120, 0));
            snapState.motion = snapClip;
            snapState.writeDefaultValues = true;
            snapState.speed = 1f;

            sm.defaultState = idleState;

            // Idle -> Latched：必须总开关开启且曾经真正插入（深度足够负）才上锁，彻底杜绝「未插先吸」
            var enter = idleState.AddTransition(latchedState);
            enter.hasExitTime = false;
            enter.duration = 0.04f;
            enter.AddCondition(AnimatorConditionMode.Less, binding.LatchEnterDepth, SpsTugConstants.ParamDepth);
            if (hasToggle) enter.AddCondition(AnimatorConditionMode.If, 0f, toggleParam);

            // Latched -> SnapBounce：超过脱钩极限位置后立刻脱钩回弹
            var releaseDepth = binding.EffectiveReleaseDepth;
            var snap = latchedState.AddTransition(snapState);
            snap.hasExitTime = false;
            snap.duration = binding.Kind == SpsTugTargetKind.BoneTransform ? 0f : 0.02f;
            snap.AddCondition(AnimatorConditionMode.Greater, releaseDepth, SpsTugConstants.ParamDepth);

            // Latched <-> Wrap：恒定权重修正形态键的触发状态
            if (wrapState != null)
            {
                var toWrap = latchedState.AddTransition(wrapState);
                toWrap.hasExitTime = false;
                toWrap.duration = Mathf.Clamp(blendSettings.preTugBlendDuration, 0f, 0.5f);
                toWrap.AddCondition(AnimatorConditionMode.Greater, blendSettings.preTugLeadDepth, SpsTugConstants.ParamDepth);

                var backToLatched = wrapState.AddTransition(latchedState);
                backToLatched.hasExitTime = false;
                backToLatched.duration = Mathf.Clamp(blendSettings.preTugBlendDuration, 0f, 0.5f);
                backToLatched.AddCondition(AnimatorConditionMode.Less, blendSettings.preTugLeadDepth, SpsTugConstants.ParamDepth);

                var wrapToSnap = wrapState.AddTransition(snapState);
                wrapToSnap.hasExitTime = false;
                wrapToSnap.duration = 0.02f;
                wrapToSnap.AddCondition(AnimatorConditionMode.Greater, releaseDepth, SpsTugConstants.ParamDepth);

                if (hasToggle)
                {
                    var wrapOff = wrapState.AddTransition(idleState);
                    wrapOff.hasExitTime = false;
                    wrapOff.duration = 0.04f;
                    wrapOff.AddCondition(AnimatorConditionMode.IfNot, 0f, toggleParam);
                }
            }

            // SnapBounce -> Idle：过冲回震播放完毕后归零
            var recover = snapState.AddTransition(idleState);
            recover.hasExitTime = true;
            recover.exitTime = 1f;
            recover.duration = 0f;

            // 兜底：深度回到极深处（重新插入）时直接从回弹态回到锁存态
            var reinsert = snapState.AddTransition(latchedState);
            reinsert.hasExitTime = false;
            reinsert.duration = 0.05f;
            reinsert.AddCondition(AnimatorConditionMode.Less, binding.LatchEnterDepth, SpsTugConstants.ParamDepth);
            if (hasToggle) reinsert.AddCondition(AnimatorConditionMode.If, 0f, toggleParam);

            // 兜底：从锁存态直接回落到未插状态（例如 Socket 被瞬移到远处）
            var unlatch = latchedState.AddTransition(idleState);
            unlatch.hasExitTime = false;
            unlatch.duration = 0.08f;
            unlatch.AddCondition(AnimatorConditionMode.Greater, Mathf.Max(releaseDepth + 0.15f, releaseDepth * 4f), SpsTugConstants.ParamDepth);

            // 总开关关闭时立即强制归零
            if (hasToggle)
            {
                var latchedOff = latchedState.AddTransition(idleState);
                latchedOff.hasExitTime = false;
                latchedOff.duration = 0.04f;
                latchedOff.AddCondition(AnimatorConditionMode.IfNot, 0f, toggleParam);

                var snapOff = snapState.AddTransition(idleState);
                snapOff.hasExitTime = false;
                snapOff.duration = 0.04f;
                snapOff.AddCondition(AnimatorConditionMode.IfNot, 0f, toggleParam);
            }
        }

        // ------------------------------------------------------------------
        // Layer 1: 半径 / 速度透传（仅路径 A 材质属性）
        // ------------------------------------------------------------------
        private static void BuildDynamicLayer(AnimatorController controller, SpsTugInstance inst, SpsTugAnimBinding binding)
        {
            var bs = inst.BlendShapeSettings;
            string wheelParam = null;
            var useManualRadiusWheel = bs != null && bs.plugFitScalePull && TryGetPlugFitWheelParam(controller, inst, out wheelParam);

            var sm = new AnimatorStateMachine { name = "Tug/Dynamic StateMachine" };
            var layer = new AnimatorControllerLayer
            {
                name = "Tug/Dynamic",
                stateMachine = sm,
                defaultWeight = 1f,
                blendingMode = AnimatorLayerBlendingMode.Override
            };
            controller.AddLayer(layer);

            // 2D Cartesian 双线性混合：同时精确透传 (Plug Radius 或手动粗细轮盘, Signed Velocity)
            var tree = new BlendTree
            {
                name = "Tug_DynamicTree",
                blendType = BlendTreeType.FreeformCartesian2D,
                blendParameter = useManualRadiusWheel ? wheelParam : SpsTugConstants.ParamPlugRadius,
                blendParameterY = SpsTugConstants.ParamVelocity,
                useAutomaticThresholds = false
            };

            const float velMin = -0.6f;
            const float velMax = 0.6f;

            if (useManualRadiusWheel)
            {
                var refR = Mathf.Max(0.008f, inst.Geometry != null ? inst.Geometry.referencePlugRadius : 0.020f);
                var minR = Mathf.Max(0.003f, refR * Mathf.Clamp(bs.plugFitMinPullScale, 0.1f, 1.0f));
                var maxR = Mathf.Max(minR + 0.005f, refR * 1.6f);

                AddDynamicCorner(tree, binding, 0f, minR, velMin, 1f / 120f);
                AddDynamicCorner(tree, binding, 1f, maxR, velMin, 1f / 120f);
                AddDynamicCorner(tree, binding, 0f, minR, velMax, 1f / 120f);
                AddDynamicCorner(tree, binding, 1f, maxR, velMax, 1f / 120f);
            }
            else
            {
                const float radiusMin = 0.002f;
                const float radiusMax = 0.08f;

                AddDynamicCorner(tree, binding, radiusMin, radiusMin, velMin, 1f / 120f);
                AddDynamicCorner(tree, binding, radiusMax, radiusMax, velMin, 1f / 120f);
                AddDynamicCorner(tree, binding, radiusMin, radiusMin, velMax, 1f / 120f);
                AddDynamicCorner(tree, binding, radiusMax, radiusMax, velMax, 1f / 120f);
            }

            var state = sm.AddState("Tracking", new Vector3(240, 120, 0));
            state.motion = tree;
            state.writeDefaultValues = true;
            sm.defaultState = state;
        }

        private static void AddDynamicCorner(BlendTree tree, SpsTugAnimBinding binding, float paramX, float shaderRadius, float velocity, float length)
        {
            var clip = NewClip($"Tug_Dyn_{shaderRadius:F3}_{velocity:F2}", length);
            var path = binding.RendererPath;
            var type = binding.Renderer.GetType();

            SetMaterialFloat(clip, path, type, SpsTugConstants.PropPlugRadius, shaderRadius, length);
            SetMaterialFloat(clip, path, type, SpsTugConstants.PropSignedVelocity, velocity, length);

            tree.AddChild(clip, new Vector2(paramX, velocity));
        }

        // ------------------------------------------------------------------
        // 姿态写入
        // ------------------------------------------------------------------
        private static void WriteSnapBlendShapeExtras(AnimationClip clip, SpsTugInstance inst, SpsTugAnimBinding binding, float length)
        {
            var bs = inst.BlendShapeSettings;
            if (bs == null || clip == null) return;

            var avatarRoot = inst.AvatarRoot;
            var mainRenderer = binding != null && binding.Renderer != null ? binding.Renderer : inst.Renderer;

            if (bs.extraBlendShapes == null) return;

            for (var i = 0; i < bs.extraBlendShapes.Count; i++)
            {
                var entry = bs.extraBlendShapes[i];
                if (entry == null || string.IsNullOrEmpty(entry.blendShapeName)) continue;

                var renderer = entry.renderer != null ? entry.renderer : mainRenderer;
                if (renderer == null) continue;

                var path = AnimationUtility.CalculateTransformPath(renderer.transform, avatarRoot.transform);
                var maxW = Mathf.Clamp(entry.targetWeight, 0f, 100f);
                if (entry.holdDuringSnapBack)
                {
                    SetBlendShapeWeight(clip, path, entry.blendShapeName, maxW, length);
                }
                else if (entry.scaleWithPull)
                {
                    SetCurve(clip, path, typeof(SkinnedMeshRenderer), "blendShape." + entry.blendShapeName, new AnimationCurve(new[]
                    {
                        new Keyframe(0f, maxW),
                        new Keyframe(length * 0.45f, 0f),
                        new Keyframe(length, 0f)
                    }));
                }
                else
                {
                    SetBlendShapeWeight(clip, path, entry.blendShapeName, 0f, length);
                }
            }
        }
        private static void WriteIdlePose(AnimationClip clip, SpsTugAnimBinding binding, SpsTugInstance inst)
        {
            const float length = 1f / 60f;
            WriteBlendShapeExtras(clip, inst, 0f, 0f, 1f, true, length);

            switch (binding.Kind)
            {
                case SpsTugTargetKind.MaterialProperties:
                    SetMaterialFloat(clip, binding.RendererPath, binding.Renderer.GetType(), SpsTugConstants.PropPullLatch, 0f, length);
                    SetMaterialFloat(clip, binding.RendererPath, binding.Renderer.GetType(), SpsTugConstants.PropDepth, 1f, length);
                    SetMaterialFloat(clip, binding.RendererPath, binding.Renderer.GetType(), SpsTugConstants.PropPlugRadius, 0.02f, length);
                    SetMaterialFloat(clip, binding.RendererPath, binding.Renderer.GetType(), SpsTugConstants.PropSignedVelocity, 0f, length);
                    break;

                case SpsTugTargetKind.BlendShape:
                    SetBlendShape(clip, binding, 0f, length);
                    SetBlendShapePushIn(clip, binding, 0f, length);
                    break;

                case SpsTugTargetKind.BoneTransform:
                    SetBoneOffset(clip, binding, 0f, length);
                    break;
            }
        }

        private static void WriteSnapPose(AnimationClip clip, SpsTugAnimBinding binding, SpsTugInstance inst)
        {
            var length = Mathf.Max(0.05f, binding.SnapBackDuration);
            WriteSnapBlendShapeExtras(clip, inst, binding, length);
            var overshoot = Mathf.Clamp01(binding.SnapOvershoot);

            // 关键帧：0s 保持满拉伸 -> 45% 快速回落并轻微反向过冲 -> 75% 二次微弱正向回弹 -> 100% 收敛归零
            var t0 = 0f;
            var t1 = length * 0.45f;
            var t2 = length * 0.75f;
            var t3 = length;

            switch (binding.Kind)
            {
                case SpsTugTargetKind.MaterialProperties:
                {
                    var path = binding.RendererPath;
                    var type = binding.Renderer.GetType();
                    SetMaterialFloatCurve(clip, path, type, SpsTugConstants.PropPullLatch, new[]
                    {
                        new Keyframe(t0, 1f),
                        new Keyframe(t1, -overshoot * 0.35f),
                        new Keyframe(t2, overshoot * 0.12f),
                        new Keyframe(t3, 0f)
                    });
                    SetMaterialFloat(clip, path, type, SpsTugConstants.PropDepth, binding.EffectiveReleaseDepth, length);
                    SetMaterialFloat(clip, path, type, SpsTugConstants.PropPlugRadius, 0.02f, length);
                    SetMaterialFloat(clip, path, type, SpsTugConstants.PropSignedVelocity, 0f, length);
                    break;
                }

                case SpsTugTargetKind.BlendShape:
                    SetBlendShapeCurve(clip, binding, new[]
                    {
                        new Keyframe(t0, 100f),
                        new Keyframe(t1, 0f),
                        new Keyframe(t3, 0f)
                    });
                    SetBlendShapePushInCurve(clip, binding, new[]
                    {
                        new Keyframe(t0, 0f),
                        new Keyframe(t1, overshoot * 45f),
                        new Keyframe(t2, overshoot * 12f),
                        new Keyframe(t3, 0f)
                    });
                    break;

                case SpsTugTargetKind.BoneTransform:
                    SetBoneOffsetCurve(clip, binding, new[]
                    {
                        new Keyframe(t0, binding.MaxPullDistance * binding.BoneAxisSign),
                        new Keyframe(t3, 0f)
                    });
                    break;
            }
        }

        private static Motion BuildLatchedMotion(AnimatorController controller, SpsTugAnimBinding binding, SpsTugInstance inst, float blendFactor)
        {
            var bs = inst.BlendShapeSettings;
            string wheelParam = null;
            var use2DPlugFit = bs != null && bs.plugFitScalePull &&
                               (binding.Kind == SpsTugTargetKind.BlendShape || binding.Kind == SpsTugTargetKind.BoneTransform) &&
                               TryGetPlugFitWheelParam(controller, inst, out wheelParam);

            var tree = new BlendTree
            {
                name = "Tug_LatchedTree",
                blendType = use2DPlugFit ? BlendTreeType.FreeformCartesian2D : BlendTreeType.Simple1D,
                blendParameter = SpsTugConstants.ParamDepth,
                blendParameterY = use2DPlugFit ? wheelParam : string.Empty,
                useAutomaticThresholds = false
            };

            var startDepth = binding.PullStartDepth;
            var endDepth = binding.EffectiveReleaseDepth;
            if (endDepth <= startDepth + 1e-4f) endDepth = startDepth + 1e-3f;
            var totalSpan = endDepth - startDepth;

            // 收集所有唯一深度断点（保证每条联动形态键的 [触发阈值 → 满值距离] 分段线性 100% 精确，且不增加任何层）
            var stops = new List<float> { startDepth, endDepth };
            if (bs != null && bs.extraBlendShapes != null)
            {
                for (var i = 0; i < bs.extraBlendShapes.Count; i++)
                {
                    var e = bs.extraBlendShapes[i];
                    if (e == null || !e.scaleWithPull || string.IsNullOrEmpty(e.blendShapeName)) continue;

                    var dTrig = startDepth + Mathf.Max(0f, e.triggerPullDistance);
                    var dFull = startDepth + Mathf.Max(0f, e.fullPullDistance);
                    if (dTrig > startDepth + 1e-4f && dTrig < endDepth - 1e-4f) stops.Add(dTrig);
                    if (dFull > startDepth + 1e-4f && dFull < endDepth - 1e-4f) stops.Add(dFull);
                }
            }

            stops.Sort();
            var uniqueStops = new List<float>(stops.Count);
            for (var i = 0; i < stops.Count; i++)
            {
                if (uniqueStops.Count == 0 || stops[i] - uniqueStops[uniqueStops.Count - 1] > 1e-4f)
                {
                    uniqueStops.Add(stops[i]);
                }
            }

            AnimationClip CreateStopClip(string suffix, float depth, float pullDist, float tMain, float pullScale)
            {
                var clip = NewClip("Tug_Latched_" + suffix, 1f / 60f);

                switch (binding.Kind)
                {
                    case SpsTugTargetKind.MaterialProperties:
                    {
                        var path = binding.RendererPath;
                        var type = binding.Renderer.GetType();
                        SetMaterialFloat(clip, path, type, SpsTugConstants.PropPullLatch, 1f, 1f / 60f);
                        SetMaterialFloat(clip, path, type, SpsTugConstants.PropDepth, depth, 1f / 60f);
                        SetMaterialFloat(clip, path, type, SpsTugConstants.PropPlugRadius, 0.02f, 1f / 60f);
                        SetMaterialFloat(clip, path, type, SpsTugConstants.PropSignedVelocity, 0f, 1f / 60f);
                        break;
                    }

                    case SpsTugTargetKind.BlendShape:
                        SetBlendShape(clip, binding, tMain * 100f * pullScale, 1f / 60f);
                        SetBlendShapePushIn(clip, binding, 0f, 1f / 60f);
                        break;

                    case SpsTugTargetKind.BoneTransform:
                        SetBoneOffset(clip, binding, binding.MaxPullDistance * binding.BoneAxisSign * tMain * pullScale, 1f / 60f);
                        break;
                }

                WriteBlendShapeExtras(clip, inst, blendFactor, pullDist, totalSpan, false, 1f / 60f);
                return clip;
            }

            if (use2DPlugFit)
            {
                var minScale = Mathf.Clamp(bs.plugFitMinPullScale, 0.1f, 1.0f);
                for (var s = 0; s < uniqueStops.Count; s++)
                {
                    var depth = uniqueStops[s];
                    var pullDist = Mathf.Max(0f, depth - startDepth);
                    var tMain = Mathf.Clamp01(pullDist / totalSpan);

                    var clipThin = CreateStopClip(s + "_Thin", depth, pullDist, tMain, minScale);
                    var clipThick = CreateStopClip(s + "_Thick", depth, pullDist, tMain, 1f);
                    tree.AddChild(clipThin, new Vector2(depth, 0f));
                    tree.AddChild(clipThick, new Vector2(depth, 1f));
                }
            }
            else
            {
                for (var s = 0; s < uniqueStops.Count; s++)
                {
                    var depth = uniqueStops[s];
                    var pullDist = Mathf.Max(0f, depth - startDepth);
                    var tMain = Mathf.Clamp01(pullDist / totalSpan);

                    var clip = CreateStopClip(s.ToString(), depth, pullDist, tMain, 1f);
                    tree.AddChild(clip, depth);
                }
            }

            return tree;
        }

        // ------------------------------------------------------------------
        // 底层曲线写入助手
        // ------------------------------------------------------------------
        private static AnimationClip NewClip(string name, float length)
        {
            return new AnimationClip { name = name, legacy = false, frameRate = 60f };
        }

        private static void SetMaterialFloat(AnimationClip clip, string path, Type type, string property, float value, float length)
        {
            var curve = AnimationCurve.Linear(0f, value, Mathf.Max(1e-4f, length), value);
            SetCurve(clip, path, type, "material." + property, curve);
        }

        private static void SetMaterialFloatCurve(AnimationClip clip, string path, Type type, string property, Keyframe[] keys)
        {
            SetCurve(clip, path, type, "material." + property, new AnimationCurve(keys));
        }

        private static void SetBlendShape(AnimationClip clip, SpsTugAnimBinding binding, float weight, float length)
        {
            SetCurve(clip, binding.RendererPath, typeof(SkinnedMeshRenderer),
                "blendShape." + binding.BlendShapeName,
                AnimationCurve.Linear(0f, weight, Mathf.Max(1e-4f, length), weight));
        }

        private static void SetBlendShapeCurve(AnimationClip clip, SpsTugAnimBinding binding, Keyframe[] keys)
        {
            SetCurve(clip, binding.RendererPath, typeof(SkinnedMeshRenderer),
                "blendShape." + binding.BlendShapeName, new AnimationCurve(keys));
        }

        private static void SetBlendShapePushIn(AnimationClip clip, SpsTugAnimBinding binding, float weight, float length)
        {
            SetCurve(clip, binding.RendererPath, typeof(SkinnedMeshRenderer),
                "blendShape." + binding.BlendShapePushInName,
                AnimationCurve.Linear(0f, weight, Mathf.Max(1e-4f, length), weight));
        }

        private static void SetBlendShapePushInCurve(AnimationClip clip, SpsTugAnimBinding binding, Keyframe[] keys)
        {
            SetCurve(clip, binding.RendererPath, typeof(SkinnedMeshRenderer),
                "blendShape." + binding.BlendShapePushInName, new AnimationCurve(keys));
        }

        private static void SetBoneOffset(AnimationClip clip, SpsTugAnimBinding binding, float z, float length)
        {
            SetCurve(clip, binding.DriverBonePath, typeof(Transform), "m_LocalPosition.z",
                AnimationCurve.Linear(0f, z, Mathf.Max(1e-4f, length), z));
        }

        private static void SetBoneOffsetCurve(AnimationClip clip, SpsTugAnimBinding binding, Keyframe[] keys)
        {
            SetCurve(clip, binding.DriverBonePath, typeof(Transform), "m_LocalPosition.z", new AnimationCurve(keys));
        }

        private static void SetCurve(AnimationClip clip, string path, Type type, string property, AnimationCurve curve)
        {
            if (string.IsNullOrEmpty(path) || type == null) return;
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, type, property), curve);
        }
    }
}
