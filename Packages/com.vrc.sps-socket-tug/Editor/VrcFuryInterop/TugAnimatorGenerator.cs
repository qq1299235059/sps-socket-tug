using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.VrcFuryInterop
{
    /// <summary>
    /// 程序化生成 FX 状态机：
    ///  - Layer 0「Tug/Pull」：迟滞锁存 + 内部抽拔强粘连 + 手动摆拍覆盖 + 崩开回弹
    ///    （Idle / Latched / InternalDrag / Wrap / ManualPose / SnapBounce），
    ///    负责驱动具体载体的形变（材质 Float / 形态键权重 / 骨骼位移）。
    ///  - Layer 1「Tug/Dynamic」（仅路径 A）：把 Plug 实时半径与轴向速度透传进材质属性，
    ///    手动摆拍开启时自动冻结为静止基准值，避免 SPS 干扰摆拍。
    ///  - 「Tug/PlugFit」：单形态键口径调节轮盘（可选）。
    ///  - 「Tug/ManualReset」：本地 0-bit 复位按钮，按下立刻将手动摆拍轮盘参数归零（可选）。
    /// 该生成器完全不知道背后是 GPU 细分还是形态键，只读取 SpsTugAnimBinding。
    /// </summary>
    internal static class TugAnimatorGenerator
    {
        /// <summary>
        /// 手动摆拍轮盘生效阈值（位于 0 与 VRChat 8-bit Float 最小步进 1/127 ≈ 0.00787 之间）。
        /// 轮盘 &gt; 0.005 时屏蔽一切 SPS 触发并由手动轮盘接管；归零（&lt; 0.005）后立即恢复 SPS 触发。
        /// </summary>
        internal const float ManualWheelActiveThreshold = 0.005f;

        /// <summary>
        /// VRCFury SPS 未吸附时将 __sps_depth_local 恒置为 100；一旦发生吸附触发立即落入 &lt; 1.0 范围。
        /// 使用 10 / 50 的宽迟滞阈值，让半径调节轮盘精准仅在 SPS 吸附期间生效且零抖动。
        /// </summary>
        internal const float SpsAttachEnterDepth = 10f;
        internal const float SpsAttachExitDepth = 50f;

        public static AnimatorController CreateController(string name)
        {
            var controller = new AnimatorController { name = name };

            controller.AddParameter(new AnimatorControllerParameter
            {
                name = SpsTugConstants.ParamDepth,
                type = AnimatorControllerParameterType.Float,
                defaultFloat = 100f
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

            var writeDefaults = ResolveWriteDefaults(inst);

            BuildPullLayer(controller, inst, writeDefaults);
            if (binding.Kind == SpsTugTargetKind.MaterialProperties)
            {
                BuildDynamicLayer(controller, inst, binding, writeDefaults);
            }

            if (binding.Kind == SpsTugTargetKind.BoneTransform && binding.TiltEnabled)
            {
                BuildTiltLayers(controller, binding, writeDefaults);
            }

            BuildPlugFitLayer(controller, inst, writeDefaults);
            BuildManualResetLayer(controller, inst, writeDefaults);
        }

        /// <summary>
        /// 自动检测目标 Avatar 现有 FX 控制器的 Write Defaults 约定：
        /// 若 Avatar 的 FX 层主要使用 WD-Off（<c>writeDefaultValues == false</c>），本插件生成的全部状态自动匹配 WD-Off，
        /// 避免纯 WD-Off 角色在不启用全局 FixWriteDefaults 时出现混用 WD 导致的动画异常；
        /// 同时所有非默认状态均显式驱动归零/活动曲线，在 WD-On 与 WD-Off 下均安全。
        /// </summary>
        internal static bool ResolveWriteDefaults(SpsTugInstance inst)
        {
            var root = inst != null ? inst.AvatarRoot : null;
            if (root == null) return true;

            var descriptor = root.GetComponent<VRCAvatarDescriptor>();
            if (descriptor == null || descriptor.baseAnimationLayers == null) return true;

            AnimatorController fxController = null;
            foreach (var layer in descriptor.baseAnimationLayers)
            {
                if (layer.type == VRCAvatarDescriptor.AnimLayerType.FX && !layer.isDefault)
                {
                    fxController = layer.animatorController as AnimatorController;
                    break;
                }
            }

            if (fxController == null || fxController.layers == null || fxController.layers.Length == 0)
            {
                return true;
            }

            var wdOnCount = 0;
            var wdOffCount = 0;
            foreach (var layer in fxController.layers)
            {
                CountWriteDefaults(layer.stateMachine, ref wdOnCount, ref wdOffCount);
            }

            if (wdOffCount > 0 && wdOffCount >= wdOnCount)
            {
                return false;
            }

            return true;
        }

        private static void CountWriteDefaults(AnimatorStateMachine sm, ref int wdOnCount, ref int wdOffCount)
        {
            if (sm == null) return;
            foreach (var childState in sm.states)
            {
                if (childState.state == null) continue;
                if (childState.state.writeDefaultValues) wdOnCount++;
                else wdOffCount++;
            }

            foreach (var subSm in sm.stateMachines)
            {
                CountWriteDefaults(subSm.stateMachine, ref wdOnCount, ref wdOffCount);
            }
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

        private static bool TryGetManualPullWheelParams(
            AnimatorController controller,
            SpsTugInstance inst,
            out string manualParam,
            out string resetParam)
        {
            var bs = inst != null ? inst.BlendShapeSettings : null;
            if (bs != null && bs.enableManualPullWheel && !string.IsNullOrWhiteSpace(bs.manualPullWheelParameter))
            {
                manualParam = bs.manualPullWheelParameter.Trim();
                resetParam = bs.GetManualPullResetParameter();
                EnsureFloatParameter(controller, manualParam, 0f);
                if (!string.IsNullOrEmpty(resetParam))
                {
                    EnsureBoolParameter(controller, resetParam, false);
                }
                return true;
            }

            manualParam = null;
            resetParam = null;
            return false;
        }

        // ------------------------------------------------------------------
        // 手动摆拍复位层：按下本地 Button（0 synced bit）立刻将手动轮盘 Float 置 0
        // ------------------------------------------------------------------
        private static void BuildManualResetLayer(AnimatorController controller, SpsTugInstance inst, bool writeDefaults)
        {
            if (!TryGetManualPullWheelParams(controller, inst, out var manualParam, out var resetParam)) return;
            if (string.IsNullOrEmpty(resetParam)) return;

            var sm = new AnimatorStateMachine { name = "Tug/ManualReset StateMachine" };
            var layer = new AnimatorControllerLayer
            {
                name = "Tug/ManualReset",
                stateMachine = sm,
                defaultWeight = 1f,
                blendingMode = AnimatorLayerBlendingMode.Override
            };
            controller.AddLayer(layer);

            var bufferClip = !writeDefaults ? NewClip("Tug_ManualReset_Empty", 1f / 60f) : null;

            var waitState = sm.AddState("Wait", new Vector3(240, 80, 0));
            waitState.motion = bufferClip;
            waitState.writeDefaultValues = writeDefaults;

            var resetState = sm.AddState("DoReset", new Vector3(240, 180, 0));
            resetState.motion = bufferClip;
            resetState.writeDefaultValues = writeDefaults;

            var driver = resetState.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
            driver.localOnly = true;
            driver.parameters = new List<VRC_AvatarParameterDriver.Parameter>
            {
                new VRC_AvatarParameterDriver.Parameter
                {
                    type = VRC_AvatarParameterDriver.ChangeType.Set,
                    name = manualParam,
                    value = 0f
                }
            };

            sm.defaultState = waitState;

            var toReset = waitState.AddTransition(resetState);
            toReset.hasExitTime = false;
            toReset.duration = 0f;
            toReset.AddCondition(AnimatorConditionMode.If, 0f, resetParam);

            var backWait = resetState.AddTransition(waitState);
            backWait.hasExitTime = false;
            backWait.duration = 0f;
            backWait.AddCondition(AnimatorConditionMode.IfNot, 0f, resetParam);
        }

        // ------------------------------------------------------------------
        // 纯单形态键半径轮盘层（标准 Override 层：仅在 SPS 吸附触发或手动摆拍时生效，
        // 脱离吸附自动平滑归零；不干涉任何牵引形变逻辑）
        // ------------------------------------------------------------------
        private static void BuildPlugFitLayer(AnimatorController controller, SpsTugInstance inst, bool writeDefaults)
        {
            var bs = inst.BlendShapeSettings;
            if (bs == null || !bs.enableWrapWheel || string.IsNullOrEmpty(bs.preTugBlendShapeName)) return;
            if (!TryGetPlugFitWheelParam(controller, inst, out var wheelParam)) return;

            var renderer = ResolvePreTugRenderer(inst, bs);
            if (renderer == null) return;

            var hasToggle = TryGetSystemToggleParam(controller, inst, out var toggleParam);
            var hasManual = TryGetManualPullWheelParams(controller, inst, out var manualParam, out _);
            var path = AnimationUtility.CalculateTransformPath(renderer.transform, inst.AvatarRoot.transform);

            var sm = new AnimatorStateMachine { name = "Tug/PlugFit StateMachine" };
            var layer = new AnimatorControllerLayer
            {
                name = "Tug/PlugFit",
                stateMachine = sm,
                defaultWeight = 1f,
                blendingMode = AnimatorLayerBlendingMode.Override
            };
            controller.AddLayer(layer);

            var clipIdle = NewClip("Tug_PlugFit_Idle", 1f / 60f);
            SetBlendShapeWeight(clipIdle, path, bs.preTugBlendShapeName, 0f, 1f / 60f);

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

            var idleState = sm.AddState("Idle", new Vector3(240, 60, 0));
            idleState.motion = clipIdle;
            idleState.writeDefaultValues = writeDefaults;

            var activeState = sm.AddState("Attached", new Vector3(240, 170, 0));
            activeState.motion = tree;
            activeState.writeDefaultValues = writeDefaults;

            sm.defaultState = idleState;

            // Idle -> Attached：SPS 发生吸附触发时（__sps_depth_local 从 100 落入 < 10）平滑生效
            var onAttach = idleState.AddTransition(activeState);
            onAttach.hasExitTime = false;
            onAttach.duration = 0.08f;
            SetInterruptible(onAttach, TransitionInterruptionSource.Source);
            onAttach.AddCondition(AnimatorConditionMode.Less, SpsAttachEnterDepth, SpsTugConstants.ParamDepth);
            if (hasToggle) onAttach.AddCondition(AnimatorConditionMode.If, 0f, toggleParam);

            // 若开启了手动摆拍轮盘，摆拍期间也同步允许口径轮盘生效，方便拍照搭配
            if (hasManual)
            {
                var onManual = idleState.AddTransition(activeState);
                onManual.hasExitTime = false;
                onManual.duration = 0.08f;
                SetInterruptible(onManual, TransitionInterruptionSource.Source);
                onManual.AddCondition(AnimatorConditionMode.Greater, ManualWheelActiveThreshold, manualParam);
                if (hasToggle) onManual.AddCondition(AnimatorConditionMode.If, 0f, toggleParam);
            }

            // Attached -> Idle：SPS 脱离吸附（__sps_depth_local 回到 100 > 50）且未在手动摆拍时平滑关闭归零
            var onDetach = activeState.AddTransition(idleState);
            onDetach.hasExitTime = false;
            onDetach.duration = 0.10f;
            SetInterruptible(onDetach, TransitionInterruptionSource.Source);
            onDetach.AddCondition(AnimatorConditionMode.Greater, SpsAttachExitDepth, SpsTugConstants.ParamDepth);
            if (hasManual) onDetach.AddCondition(AnimatorConditionMode.Less, ManualWheelActiveThreshold, manualParam);

            // 总开关关闭时立即归零
            if (hasToggle)
            {
                var onToggleOff = activeState.AddTransition(idleState);
                onToggleOff.hasExitTime = false;
                onToggleOff.duration = 0.05f;
                SetInterruptible(onToggleOff, TransitionInterruptionSource.Source);
                onToggleOff.AddCondition(AnimatorConditionMode.IfNot, 0f, toggleParam);
            }
        }

        private static void SetInterruptible(AnimatorStateTransition tr, TransitionInterruptionSource source)
        {
            if (tr == null) return;
            tr.interruptionSource = source;
            tr.orderedInterruption = false;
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
        private static void BuildTiltLayers(AnimatorController controller, SpsTugAnimBinding binding, bool writeDefaults)
        {
            if (string.IsNullOrEmpty(binding.TiltUpParam) || string.IsNullOrEmpty(binding.TiltDownParam) ||
                string.IsNullOrEmpty(binding.TiltLeftParam) || string.IsNullOrEmpty(binding.TiltRightParam))
            {
                return;
            }

            var maxAngle = Mathf.Clamp(binding.TiltMaxAngle, 0f, 60f);
            AddTiltLayer(controller, "Tug/TiltPitch", binding.TiltDownParam, binding.TiltUpParam,
                "m_LocalEulerAngles.x", maxAngle, writeDefaults);
            AddTiltLayer(controller, "Tug/TiltYaw", binding.TiltRightParam, binding.TiltLeftParam,
                "m_LocalEulerAngles.y", maxAngle, writeDefaults);
        }

        private static void AddTiltLayer(
            AnimatorController controller,
            string layerName,
            string positiveParam,
            string negativeParam,
            string propertyName,
            float maxAngle,
            bool writeDefaults)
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
            state.writeDefaultValues = writeDefaults;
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
        // Layer 0: 迟滞锁存 + 内部抽拔强粘连 + 手动摆拍锁定 + 崩开回弹
        // ------------------------------------------------------------------
        private static void BuildPullLayer(AnimatorController controller, SpsTugInstance inst, bool writeDefaults)
        {
            var binding = inst.Binding;
            var blendSettings = inst.BlendShapeSettings;
            var dynamics = inst.Dynamics;
            var hasToggle = TryGetSystemToggleParam(controller, inst, out var toggleParam);
            var hasManual = TryGetManualPullWheelParams(controller, inst, out var manualParam, out _);
            var hasInternalDrag = dynamics != null && dynamics.enableInternalDrag;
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
            idleState.writeDefaultValues = writeDefaults;

            var latchedState = sm.AddState("Latched", new Vector3(240, 120, 0));
            latchedState.motion = BuildLatchedMotion(controller, binding, inst, 0f, 0f);
            latchedState.writeDefaultValues = writeDefaults;

            AnimatorState internalDragState = null;
            if (hasInternalDrag)
            {
                var dragFloor = Mathf.Clamp(dynamics.internalDragStrength, 0.1f, 1f);
                internalDragState = sm.AddState("InternalDrag", new Vector3(240, 210, 0));
                internalDragState.motion = BuildLatchedMotion(controller, binding, inst, hasCorrectionShapes ? 1f : 0f, dragFloor);
                internalDragState.writeDefaultValues = writeDefaults;
            }

            AnimatorState wrapState = null;
            if (enableWrap)
            {
                wrapState = sm.AddState("Wrap", new Vector3(380, 210, 0));
                wrapState.motion = BuildLatchedMotion(controller, binding, inst, 1f, 0f);
                wrapState.writeDefaultValues = writeDefaults;
            }

            AnimatorState manualState = null;
            if (hasManual)
            {
                manualState = sm.AddState("ManualPose", new Vector3(480, 40, 0));
                manualState.motion = BuildManualPoseMotion(binding, inst, manualParam, hasCorrectionShapes);
                manualState.writeDefaultValues = writeDefaults;
            }

            var snapState = sm.AddState("SnapBounce", new Vector3(500, 140, 0));
            snapState.motion = snapClip;
            snapState.writeDefaultValues = writeDefaults;
            snapState.speed = 1f;

            sm.defaultState = idleState;

            var releaseDepth = binding.EffectiveReleaseDepth;
            var emergencyDepth = Mathf.Max(releaseDepth + 0.15f, releaseDepth * 4f);
            // 脱钩瞬间原状态已处于 100% 满牵引，SnapBounce 第 0 帧同样从 100% 起跳，
            // 使用 0s 瞬切既无视觉跳变，又彻底消除中速过极限时的过渡滞涩感。
            const float snapDuration = 0f;

            // Idle -> Latched：必须总开关开启、未处于手动摆拍模式且曾经真正插入才上锁
            var enter = idleState.AddTransition(latchedState);
            enter.hasExitTime = false;
            enter.duration = 0.04f;
            SetInterruptible(enter, TransitionInterruptionSource.Source);
            enter.AddCondition(AnimatorConditionMode.Less, binding.LatchEnterDepth, SpsTugConstants.ParamDepth);
            if (hasToggle) enter.AddCondition(AnimatorConditionMode.If, 0f, toggleParam);
            if (hasManual) enter.AddCondition(AnimatorConditionMode.Less, ManualWheelActiveThreshold, manualParam);

            // Latched -> SnapBounce（最高优先级 #1）：超过脱钩极限位置后 0 延迟立刻脱钩回弹
            var snap = latchedState.AddTransition(snapState);
            snap.hasExitTime = false;
            snap.duration = snapDuration;
            snap.AddCondition(AnimatorConditionMode.Greater, releaseDepth, SpsTugConstants.ParamDepth);

            // Latched <-> InternalDrag：深处开始往外拔时立刻触发粘连牵引并持续锁持；
            // 向内推回时通过较柔和的 internalDragReleaseDuration（默认 0.35s）缓动回落，
            // 且全部过渡均开启 SourceThenDestination 抢占，确保任何速度下越过极限环都 0ms 瞬断回弹、零滞涩！
            if (internalDragState != null)
            {
                var triggerVel = Mathf.Clamp(dynamics.internalDragTriggerVelocity, 0.002f, 0.5f);
                var pushBackVel = Mathf.Max(0.02f, triggerVel * 1.1f);
                var dragEngageBlend = Mathf.Clamp(dynamics.internalDragBlendDuration, 0.02f, 0.4f);
                var dragReleaseEase = Mathf.Clamp(dynamics.internalDragReleaseDuration, 0.05f, 0.8f);

                // InternalDrag -> SnapBounce 必须排在第一位（最高优先级）
                var dragToSnap = internalDragState.AddTransition(snapState);
                dragToSnap.hasExitTime = false;
                dragToSnap.duration = snapDuration;
                dragToSnap.AddCondition(AnimatorConditionMode.Greater, releaseDepth, SpsTugConstants.ParamDepth);

                var toDrag = latchedState.AddTransition(internalDragState);
                toDrag.hasExitTime = false;
                toDrag.duration = dragEngageBlend;
                SetInterruptible(toDrag, TransitionInterruptionSource.SourceThenDestination);
                toDrag.AddCondition(AnimatorConditionMode.Greater, triggerVel, SpsTugConstants.ParamVelocity);
                if (hasToggle) toDrag.AddCondition(AnimatorConditionMode.If, 0f, toggleParam);
                if (hasManual) toDrag.AddCondition(AnimatorConditionMode.Less, ManualWheelActiveThreshold, manualParam);

                var dragBackToLatched = internalDragState.AddTransition(latchedState);
                dragBackToLatched.hasExitTime = false;
                dragBackToLatched.duration = dragReleaseEase;
                SetInterruptible(dragBackToLatched, TransitionInterruptionSource.SourceThenDestination);
                dragBackToLatched.AddCondition(AnimatorConditionMode.Less, -pushBackVel, SpsTugConstants.ParamVelocity);

                var dragEmergencyUnlatch = internalDragState.AddTransition(idleState);
                dragEmergencyUnlatch.hasExitTime = false;
                dragEmergencyUnlatch.duration = 0.06f;
                SetInterruptible(dragEmergencyUnlatch, TransitionInterruptionSource.Source);
                dragEmergencyUnlatch.AddCondition(AnimatorConditionMode.Greater, emergencyDepth, SpsTugConstants.ParamDepth);

                if (hasToggle)
                {
                    var dragOff = internalDragState.AddTransition(idleState);
                    dragOff.hasExitTime = false;
                    dragOff.duration = 0.04f;
                    dragOff.AddCondition(AnimatorConditionMode.IfNot, 0f, toggleParam);
                }
            }

            // Latched <-> Wrap：恒定权重修正形态键的触发状态（SnapBounce 同样排第一位，过渡可被抢占）
            if (wrapState != null)
            {
                var wrapToSnap = wrapState.AddTransition(snapState);
                wrapToSnap.hasExitTime = false;
                wrapToSnap.duration = snapDuration;
                wrapToSnap.AddCondition(AnimatorConditionMode.Greater, releaseDepth, SpsTugConstants.ParamDepth);

                var toWrap = latchedState.AddTransition(wrapState);
                toWrap.hasExitTime = false;
                toWrap.duration = 0.06f;
                SetInterruptible(toWrap, TransitionInterruptionSource.SourceThenDestination);
                toWrap.AddCondition(AnimatorConditionMode.Greater, binding.PullStartDepth, SpsTugConstants.ParamDepth);

                var backToLatched = wrapState.AddTransition(latchedState);
                backToLatched.hasExitTime = false;
                backToLatched.duration = 0.06f;
                SetInterruptible(backToLatched, TransitionInterruptionSource.SourceThenDestination);
                backToLatched.AddCondition(AnimatorConditionMode.Less, binding.PullStartDepth, SpsTugConstants.ParamDepth);

                if (internalDragState != null)
                {
                    var triggerVel = Mathf.Clamp(dynamics.internalDragTriggerVelocity, 0.002f, 0.5f);
                    var dragEngageBlend = Mathf.Clamp(dynamics.internalDragBlendDuration, 0.02f, 0.4f);

                    var wrapToDrag = wrapState.AddTransition(internalDragState);
                    wrapToDrag.hasExitTime = false;
                    wrapToDrag.duration = dragEngageBlend;
                    SetInterruptible(wrapToDrag, TransitionInterruptionSource.SourceThenDestination);
                    wrapToDrag.AddCondition(AnimatorConditionMode.Greater, triggerVel, SpsTugConstants.ParamVelocity);
                    if (hasToggle) wrapToDrag.AddCondition(AnimatorConditionMode.If, 0f, toggleParam);
                    if (hasManual) wrapToDrag.AddCondition(AnimatorConditionMode.Less, ManualWheelActiveThreshold, manualParam);
                }

                if (hasToggle)
                {
                    var wrapOff = wrapState.AddTransition(idleState);
                    wrapOff.hasExitTime = false;
                    wrapOff.duration = 0.04f;
                    wrapOff.AddCondition(AnimatorConditionMode.IfNot, 0f, toggleParam);
                }
            }

            // ManualPose：任意状态一旦手动轮盘 > 0 立即接管并屏蔽 SPS，归零后自动回到 Idle 恢复 SPS
            if (manualState != null)
            {
                var idleToManual = idleState.AddTransition(manualState);
                idleToManual.hasExitTime = false;
                idleToManual.duration = 0.04f;
                SetInterruptible(idleToManual, TransitionInterruptionSource.Source);
                idleToManual.AddCondition(AnimatorConditionMode.Greater, ManualWheelActiveThreshold, manualParam);
                if (hasToggle) idleToManual.AddCondition(AnimatorConditionMode.If, 0f, toggleParam);

                var latchedToManual = latchedState.AddTransition(manualState);
                latchedToManual.hasExitTime = false;
                latchedToManual.duration = 0.04f;
                SetInterruptible(latchedToManual, TransitionInterruptionSource.Source);
                latchedToManual.AddCondition(AnimatorConditionMode.Greater, ManualWheelActiveThreshold, manualParam);

                if (internalDragState != null)
                {
                    var dragToManual = internalDragState.AddTransition(manualState);
                    dragToManual.hasExitTime = false;
                    dragToManual.duration = 0.04f;
                    SetInterruptible(dragToManual, TransitionInterruptionSource.Source);
                    dragToManual.AddCondition(AnimatorConditionMode.Greater, ManualWheelActiveThreshold, manualParam);
                }

                if (wrapState != null)
                {
                    var wrapToManual = wrapState.AddTransition(manualState);
                    wrapToManual.hasExitTime = false;
                    wrapToManual.duration = 0.04f;
                    SetInterruptible(wrapToManual, TransitionInterruptionSource.Source);
                    wrapToManual.AddCondition(AnimatorConditionMode.Greater, ManualWheelActiveThreshold, manualParam);
                }

                var snapToManual = snapState.AddTransition(manualState);
                snapToManual.hasExitTime = false;
                snapToManual.duration = 0.04f;
                SetInterruptible(snapToManual, TransitionInterruptionSource.Source);
                snapToManual.AddCondition(AnimatorConditionMode.Greater, ManualWheelActiveThreshold, manualParam);

                var manualToIdle = manualState.AddTransition(idleState);
                manualToIdle.hasExitTime = false;
                manualToIdle.duration = 0.06f;
                SetInterruptible(manualToIdle, TransitionInterruptionSource.Source);
                manualToIdle.AddCondition(AnimatorConditionMode.Less, ManualWheelActiveThreshold, manualParam);

                if (hasToggle)
                {
                    var manualOff = manualState.AddTransition(idleState);
                    manualOff.hasExitTime = false;
                    manualOff.duration = 0.04f;
                    manualOff.AddCondition(AnimatorConditionMode.IfNot, 0f, toggleParam);
                }
            }

            // SnapBounce -> Idle：过冲回震播放完毕后归零
            var recover = snapState.AddTransition(idleState);
            recover.hasExitTime = true;
            recover.exitTime = 1f;
            recover.duration = 0f;

            // 兜底：深度回到极深处（重新插入）时直接从回弹态回到锁存态（手动摆拍开启时禁止触发）
            var reinsert = snapState.AddTransition(latchedState);
            reinsert.hasExitTime = false;
            reinsert.duration = 0.05f;
            SetInterruptible(reinsert, TransitionInterruptionSource.Source);
            reinsert.AddCondition(AnimatorConditionMode.Less, binding.LatchEnterDepth, SpsTugConstants.ParamDepth);
            if (hasToggle) reinsert.AddCondition(AnimatorConditionMode.If, 0f, toggleParam);
            if (hasManual) reinsert.AddCondition(AnimatorConditionMode.Less, ManualWheelActiveThreshold, manualParam);

            // 兜底：从锁存态直接回落到未插状态（例如 Socket 被瞬移到远处）
            var unlatch = latchedState.AddTransition(idleState);
            unlatch.hasExitTime = false;
            unlatch.duration = 0.06f;
            SetInterruptible(unlatch, TransitionInterruptionSource.Source);
            unlatch.AddCondition(AnimatorConditionMode.Greater, emergencyDepth, SpsTugConstants.ParamDepth);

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
        // Layer 1: 半径 / 速度透传（仅路径 A 材质属性，过极限回弹或手动摆拍期间自动静默）
        // ------------------------------------------------------------------
        private static void BuildDynamicLayer(AnimatorController controller, SpsTugInstance inst, SpsTugAnimBinding binding, bool writeDefaults)
        {
            var hasManual = TryGetManualPullWheelParams(controller, inst, out var manualParam, out _);
            var sm = new AnimatorStateMachine { name = "Tug/Dynamic StateMachine" };
            var layer = new AnimatorControllerLayer
            {
                name = "Tug/Dynamic",
                stateMachine = sm,
                defaultWeight = 1f,
                blendingMode = AnimatorLayerBlendingMode.Override
            };
            controller.AddLayer(layer);

            // 2D Cartesian 双线性混合：精确透传 (SPS Plug Radius, Signed Velocity)
            var tree = new BlendTree
            {
                name = "Tug_DynamicTree",
                blendType = BlendTreeType.FreeformCartesian2D,
                blendParameter = SpsTugConstants.ParamPlugRadius,
                blendParameterY = SpsTugConstants.ParamVelocity,
                useAutomaticThresholds = false
            };

            const float velMin = -0.6f;
            const float velMax = 0.6f;
            const float radiusMin = 0.002f;
            const float radiusMax = 0.08f;

            AddDynamicCorner(tree, binding, radiusMin, radiusMin, velMin, 1f / 120f);
            AddDynamicCorner(tree, binding, radiusMax, radiusMax, velMin, 1f / 120f);
            AddDynamicCorner(tree, binding, radiusMin, radiusMin, velMax, 1f / 120f);
            AddDynamicCorner(tree, binding, radiusMax, radiusMax, velMax, 1f / 120f);

            var state = sm.AddState("Tracking", new Vector3(240, 120, 0));
            state.motion = tree;
            state.writeDefaultValues = writeDefaults;
            sm.defaultState = state;

            // 过脱钩极限或手动摆拍时静默速度尾流（避免平滑速度在 SnapBounce 期间反向拖拽产生滞涩）
            var refRadius = inst != null && inst.Geometry != null
                ? Mathf.Clamp(inst.Geometry.referencePlugRadius, 0.005f, 0.08f)
                : 0.02f;
            var freezeClip = NewClip("Tug_Dyn_NeutralFreeze", 1f / 60f);
            var path = binding.RendererPath;
            var type = binding.Renderer.GetType();
            SetMaterialFloat(freezeClip, path, type, SpsTugConstants.PropPlugRadius, refRadius, 1f / 60f);
            SetMaterialFloat(freezeClip, path, type, SpsTugConstants.PropSignedVelocity, 0f, 1f / 60f);

            var freezeState = sm.AddState(hasManual ? "ManualFreeze" : "SnapFreeze", new Vector3(480, 120, 0));
            freezeState.motion = freezeClip;
            freezeState.writeDefaultValues = writeDefaults;

            var releaseDepth = binding.EffectiveReleaseDepth;
            var toSnapFreeze = state.AddTransition(freezeState);
            toSnapFreeze.hasExitTime = false;
            toSnapFreeze.duration = 0.02f;
            SetInterruptible(toSnapFreeze, TransitionInterruptionSource.Source);
            toSnapFreeze.AddCondition(AnimatorConditionMode.Greater, releaseDepth, SpsTugConstants.ParamDepth);

            if (hasManual)
            {
                var toManualFreeze = state.AddTransition(freezeState);
                toManualFreeze.hasExitTime = false;
                toManualFreeze.duration = 0.04f;
                SetInterruptible(toManualFreeze, TransitionInterruptionSource.Source);
                toManualFreeze.AddCondition(AnimatorConditionMode.Greater, ManualWheelActiveThreshold, manualParam);
            }

            var backTrack = freezeState.AddTransition(state);
            backTrack.hasExitTime = false;
            backTrack.duration = 0.04f;
            SetInterruptible(backTrack, TransitionInterruptionSource.Source);
            backTrack.AddCondition(AnimatorConditionMode.Less, releaseDepth, SpsTugConstants.ParamDepth);
            if (hasManual)
            {
                backTrack.AddCondition(AnimatorConditionMode.Less, ManualWheelActiveThreshold, manualParam);
            }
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
                    var t1 = length * 0.42f;
                    var slope = -maxW / Mathf.Max(1e-4f, t1) * 1.4f;
                    SetCurve(clip, path, typeof(SkinnedMeshRenderer), "blendShape." + entry.blendShapeName, new AnimationCurve(new[]
                    {
                        new Keyframe(0f, maxW, 0f, slope),
                        new Keyframe(t1, 0f, 0f, 0f),
                        new Keyframe(length, 0f, 0f, 0f)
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

            // 关键帧：0s 即刻以干脆初速度回弹（无平缓卡顿平台）-> 42% 到达反向过冲谷底 -> 75% 微弱二次回弹 -> 100% 归零
            var t0 = 0f;
            var t1 = length * 0.42f;
            var t2 = length * 0.75f;
            var t3 = length;

            switch (binding.Kind)
            {
                case SpsTugTargetKind.MaterialProperties:
                {
                    var path = binding.RendererPath;
                    var type = binding.Renderer.GetType();
                    var trough = -overshoot * 0.35f;
                    var launchSlope = (trough - 1f) / Mathf.Max(1e-4f, t1) * 1.35f;
                    SetMaterialFloatCurve(clip, path, type, SpsTugConstants.PropPullLatch, new[]
                    {
                        new Keyframe(t0, 1f, 0f, launchSlope),
                        new Keyframe(t1, trough, 0f, 0f),
                        new Keyframe(t2, overshoot * 0.12f, 0f, 0f),
                        new Keyframe(t3, 0f, 0f, 0f)
                    });
                    SetMaterialFloat(clip, path, type, SpsTugConstants.PropDepth, binding.EffectiveReleaseDepth, length);
                    SetMaterialFloat(clip, path, type, SpsTugConstants.PropPlugRadius, 0.02f, length);
                    SetMaterialFloat(clip, path, type, SpsTugConstants.PropSignedVelocity, 0f, length);
                    break;
                }

                case SpsTugTargetKind.BlendShape:
                {
                    var pullSlope = -100f / Mathf.Max(1e-4f, t1) * 1.4f;
                    SetBlendShapeCurve(clip, binding, new[]
                    {
                        new Keyframe(t0, 100f, 0f, pullSlope),
                        new Keyframe(t1, 0f, 0f, 0f),
                        new Keyframe(t3, 0f, 0f, 0f)
                    });
                    SetBlendShapePushInCurve(clip, binding, new[]
                    {
                        new Keyframe(t0, 0f, 0f, 0f),
                        new Keyframe(t1, overshoot * 45f, 0f, 0f),
                        new Keyframe(t2, overshoot * 12f, 0f, 0f),
                        new Keyframe(t3, 0f, 0f, 0f)
                    });
                    break;
                }

                case SpsTugTargetKind.BoneTransform:
                    SetBoneOffsetCurve(clip, binding, new[]
                    {
                        new Keyframe(t0, binding.MaxPullDistance * binding.BoneAxisSign),
                        new Keyframe(t3, 0f)
                    });
                    break;
            }
        }

        private static Motion BuildLatchedMotion(
            AnimatorController controller,
            SpsTugAnimBinding binding,
            SpsTugInstance inst,
            float blendFactor,
            float minPullFloor = 0f)
        {
            var bs = inst.BlendShapeSettings;
            var floor = Mathf.Clamp01(minPullFloor);

            var tree = new BlendTree
            {
                name = floor > 1e-4f ? "Tug_InternalDragTree" : "Tug_LatchedTree",
                blendType = BlendTreeType.Simple1D,
                blendParameter = SpsTugConstants.ParamDepth,
                useAutomaticThresholds = false
            };

            var startDepth = binding.PullStartDepth;
            var endDepth = binding.EffectiveReleaseDepth;
            if (endDepth <= startDepth + 1e-4f) endDepth = startDepth + 1e-3f;
            var totalSpan = endDepth - startDepth;

            // 收集所有唯一深度断点（保证每条联动形态键的 [触发阈值 → 满值距离] 与内部抽拔保底转折点 100% 精确）
            var stops = new List<float> { startDepth, endDepth };
            if (floor > 1e-4f && floor < 1f - 1e-4f)
            {
                stops.Add(startDepth + floor * totalSpan);
            }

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

            var refRadius = inst != null && inst.Geometry != null
                ? Mathf.Clamp(inst.Geometry.referencePlugRadius, 0.005f, 0.08f)
                : 0.02f;

            AnimationClip CreateStopClip(string suffix, float effectiveDepth, float pullDist, float effectiveT)
            {
                var clipPrefix = floor > 1e-4f ? "Tug_InternalDrag_" : "Tug_Latched_";
                var clip = NewClip(clipPrefix + suffix, 1f / 60f);

                switch (binding.Kind)
                {
                    case SpsTugTargetKind.MaterialProperties:
                    {
                        var path = binding.RendererPath;
                        var type = binding.Renderer.GetType();
                        SetMaterialFloat(clip, path, type, SpsTugConstants.PropPullLatch, 1f, 1f / 60f);
                        SetMaterialFloat(clip, path, type, SpsTugConstants.PropDepth, effectiveDepth, 1f / 60f);
                        SetMaterialFloat(clip, path, type, SpsTugConstants.PropPlugRadius, refRadius, 1f / 60f);
                        SetMaterialFloat(clip, path, type, SpsTugConstants.PropSignedVelocity, 0f, 1f / 60f);
                        break;
                    }

                    case SpsTugTargetKind.BlendShape:
                        SetBlendShape(clip, binding, effectiveT * 100f, 1f / 60f);
                        SetBlendShapePushIn(clip, binding, 0f, 1f / 60f);
                        break;

                    case SpsTugTargetKind.BoneTransform:
                        SetBoneOffset(clip, binding, binding.MaxPullDistance * binding.BoneAxisSign * effectiveT, 1f / 60f);
                        break;
                }

                WriteBlendShapeExtras(clip, inst, blendFactor, pullDist, totalSpan, false, 1f / 60f);
                return clip;
            }

            for (var s = 0; s < uniqueStops.Count; s++)
            {
                var depth = uniqueStops[s];
                var rawPullDist = Mathf.Max(0f, depth - startDepth);
                var tMain = Mathf.Clamp01(rawPullDist / totalSpan);
                var effectiveT = Mathf.Max(floor, tMain);
                var effectiveDepth = Mathf.Lerp(startDepth, endDepth, effectiveT);
                var effectivePullDist = effectiveT * totalSpan;

                var clip = CreateStopClip(s.ToString(), effectiveDepth, effectivePullDist, effectiveT);
                tree.AddChild(clip, depth);
            }

            return tree;
        }

        /// <summary>
        /// 构建手动摆拍轮盘 0% ~ 100% 的 1D BlendTree（所有路径与联动形态键按拉扯进度线性同步）。
        /// </summary>
        private static Motion BuildManualPoseMotion(
            SpsTugAnimBinding binding,
            SpsTugInstance inst,
            string manualParam,
            bool hasCorrectionShapes)
        {
            var bs = inst.BlendShapeSettings;
            var tree = new BlendTree
            {
                name = "Tug_ManualPoseTree",
                blendType = BlendTreeType.Simple1D,
                blendParameter = manualParam,
                useAutomaticThresholds = false
            };

            var startDepth = binding.PullStartDepth;
            var endDepth = binding.EffectiveReleaseDepth;
            if (endDepth <= startDepth + 1e-4f) endDepth = startDepth + 1e-3f;
            var totalSpan = endDepth - startDepth;

            var stops = new List<float> { 0f, 1f };
            if (hasCorrectionShapes)
            {
                stops.Add(0.05f);
            }

            if (bs != null && bs.extraBlendShapes != null)
            {
                for (var i = 0; i < bs.extraBlendShapes.Count; i++)
                {
                    var e = bs.extraBlendShapes[i];
                    if (e == null || !e.scaleWithPull || string.IsNullOrEmpty(e.blendShapeName)) continue;

                    var tTrig = Mathf.Clamp01(Mathf.Max(0f, e.triggerPullDistance) / totalSpan);
                    var tFull = Mathf.Clamp01(Mathf.Max(0f, e.fullPullDistance) / totalSpan);
                    if (tTrig > 1e-4f && tTrig < 1f - 1e-4f) stops.Add(tTrig);
                    if (tFull > 1e-4f && tFull < 1f - 1e-4f) stops.Add(tFull);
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

            var refRadius = inst != null && inst.Geometry != null
                ? Mathf.Clamp(inst.Geometry.referencePlugRadius, 0.005f, 0.08f)
                : 0.02f;

            for (var s = 0; s < uniqueStops.Count; s++)
            {
                var t = uniqueStops[s];
                var effectiveDepth = Mathf.Lerp(startDepth, endDepth, t);
                var pullDist = t * totalSpan;
                var clip = NewClip("Tug_Manual_" + s, 1f / 60f);

                switch (binding.Kind)
                {
                    case SpsTugTargetKind.MaterialProperties:
                    {
                        var path = binding.RendererPath;
                        var type = binding.Renderer.GetType();
                        SetMaterialFloat(clip, path, type, SpsTugConstants.PropPullLatch, 1f, 1f / 60f);
                        SetMaterialFloat(clip, path, type, SpsTugConstants.PropDepth, effectiveDepth, 1f / 60f);
                        SetMaterialFloat(clip, path, type, SpsTugConstants.PropPlugRadius, refRadius, 1f / 60f);
                        SetMaterialFloat(clip, path, type, SpsTugConstants.PropSignedVelocity, 0f, 1f / 60f);
                        break;
                    }

                    case SpsTugTargetKind.BlendShape:
                        SetBlendShape(clip, binding, t * 100f, 1f / 60f);
                        SetBlendShapePushIn(clip, binding, 0f, 1f / 60f);
                        break;

                    case SpsTugTargetKind.BoneTransform:
                        SetBoneOffset(clip, binding, binding.MaxPullDistance * binding.BoneAxisSign * t, 1f / 60f);
                        break;
                }

                var wrapFactor = hasCorrectionShapes && t > 1e-4f ? 1f : 0f;
                WriteBlendShapeExtras(clip, inst, wrapFactor, pullDist, totalSpan, t <= 1e-4f, 1f / 60f);
                tree.AddChild(clip, t);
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
