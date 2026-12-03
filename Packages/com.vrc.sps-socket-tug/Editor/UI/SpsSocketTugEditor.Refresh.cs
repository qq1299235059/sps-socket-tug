using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using VRC.SDK3.Avatars.ScriptableObjects;
using Vrc.SpsSocketTug;
using Vrc.SpsSocketTug.Editor.Backends.PathA;
using Vrc.SpsSocketTug.Editor.Core;
using Vrc.SpsSocketTug.Editor.Plugin;
using Vrc.SpsSocketTug.Editor.Tools;


namespace Vrc.SpsSocketTug.Editor.UI
{
    public sealed partial class SpsSocketTugEditor
    {
        // ==================================================================
        // 全量状态刷新
        // ==================================================================

        private void RefreshAllFromComponent()
        {
            var comp = FirstComponent;
            if (comp == null || _root == null) return;

            _suppressCallbacks = true;
            try
            {
                serializedObject.Update();

                // Hero & 诊断
                RefreshDiagnostics(comp);

                // Tab 0
                _socketField.SetValueWithoutNotify(comp.targetSpsSocket);
                _meshField.SetValueWithoutNotify(comp.targetMesh);
                _maskField.SetValueWithoutNotify(comp.stretchMask);

                RefreshMeshAndSubmesh(comp);
                RefreshMaskThumb(comp);
                _previewStretchVal.text = FormatPreviewStretch(_previewStretch);
                SyncPreviewFlags();
                RefreshPreviewStatusOnly();

                // Tab 1
                var geo = comp.geometry ?? new SpsTugGeometrySettings();
                var dyn = comp.dynamics ?? new SpsTugDynamicsSettings();
                SetSlider(_slMaxPull, _lbMaxPull, geo.maxPullDistance, v => $"{v * 1000f:F1} mm");
                SetSlider(_slSnapRelease, _lbSnapRelease, geo.snapReleaseDepth, SpsTugL10n.FormatSignedMm);
                SetSlider(_slPullStart, _lbPullStart, geo.pullStartDepth, SpsTugL10n.FormatSignedMm);
                SetSlider(_slLatchEnter, _lbLatchEnter, geo.latchEnterDepth, v => $"{v * 1000f:F1} mm");
                SetSlider(_slFalloff, _lbFalloff, geo.falloffPower, v => $"{v:F2}");

                _tgInternalDrag.SetValueWithoutNotify(dyn.enableInternalDrag);
                _internalDragGroup.EnableInClassList("sps-hidden", !dyn.enableInternalDrag);
                SetSlider(_slInternalDragStrength, _lbInternalDragStrength, dyn.internalDragStrength, v => $"{v * 100f:F0}%");
                SetSlider(_slInternalDragVel, _lbInternalDragVel, dyn.internalDragTriggerVelocity, v => $"{v:F3} m/s");
                SetSlider(_slInternalDragBlend, _lbInternalDragBlend, dyn.internalDragBlendDuration, SpsTugL10n.FormatSeconds);
                SetSlider(_slInternalDragRelease, _lbInternalDragRelease, dyn.internalDragReleaseDuration, SpsTugL10n.FormatSeconds);

                _tgVelocityFriction.SetValueWithoutNotify(dyn.enableVelocityFriction);
                _velocityGroup.EnableInClassList("sps-hidden", !dyn.enableVelocityFriction);
                SetSlider(_slPushIn, _lbPushIn, dyn.pushInStrength, v => $"{v * 100f:F0}%");
                SetSlider(_slVelBoost, _lbVelBoost, dyn.velocityPullBoost, v => $"{v * 1000f:F1} mm");
                SetSlider(_slVelSmooth, _lbVelSmooth, dyn.velocitySmoothing, SpsTugL10n.FormatSeconds);
                SetSlider(_slSnapDur, _lbSnapDur, dyn.snapBackDuration, SpsTugL10n.FormatSeconds);
                SetSlider(_slSnapBounce, _lbSnapBounce, dyn.snapOvershootBounce, v => $"{v * 100f:F0}%");

                _tgScaleByRadius.SetValueWithoutNotify(geo.scaleByPlugRadius);
                _refRadiusRow.EnableInClassList("sps-hidden", !geo.scaleByPlugRadius);
                SetSlider(_slRefRadius, _lbRefRadius, geo.referencePlugRadius, v => $"{v * 1000f:F1} mm");
                _tgAutoPolarity.SetValueWithoutNotify(geo.autoDetectAxisPolarity);
                _tgInvertAxis.SetValueWithoutNotify(geo.invertOutwardAxis);
                _tgOverrideAxis.SetValueWithoutNotify(geo.overrideSocketAxis);
                _overrideAxisGroup.EnableInClassList("sps-hidden", !geo.overrideSocketAxis);
                _vfOriginOffset.SetValueWithoutNotify(geo.localOriginOffset);
                _vfOutwardAxis.SetValueWithoutNotify(geo.localOutwardAxis);

                UpdateDiagrams();

                // Tab 2: 菜单与适配
                var bs = comp.blendShapes ?? new SpsTugBlendShapeSettings();
                _tgSystemToggle.SetValueWithoutNotify(bs.enableSystemToggle);
                _systemToggleBody.EnableInClassList("sps-hidden", !bs.enableSystemToggle);
                _tgSystemDefaultOn.SetValueWithoutNotify(bs.systemToggleDefaultOn);
                _tfMenuFolder.SetValueWithoutNotify(bs.menuFolderName ?? string.Empty);
                _ofMenuInstallTarget.SetValueWithoutNotify(bs.menuInstallTarget);
                _tfToggleParam.SetValueWithoutNotify(bs.systemToggleParameter ?? string.Empty);
                _tfWrapParam.SetValueWithoutNotify(bs.wrapWheelParameter ?? string.Empty);
                _tfManualParam.SetValueWithoutNotify(bs.manualPullWheelParameter ?? string.Empty);
                _tfManualResetParam.SetValueWithoutNotify(bs.manualPullResetParameter ?? string.Empty);

                _tgManualWheel.SetValueWithoutNotify(bs.enableManualPullWheel);
                _manualWheelBody.EnableInClassList("sps-hidden", !bs.enableManualPullWheel);

                _tgWrapWheel.SetValueWithoutNotify(bs.enableWrapWheel);
                _wrapWheelBody.EnableInClassList("sps-hidden", !bs.enableWrapWheel);
                UpdateBlendShapePickerButton(_preTugPickerBtn, comp.targetMesh, bs.preTugBlendShapeName);
                SetSlider(_slWheelDefault, _lbWheelDefault, bs.wrapWheelDefaultValue, v => $"{v * 100f:F0}%");
                SetSlider(_slWrapWheelMax, _lbWrapWheelMax, bs.wrapWheelMaxWeight, v => $"{v:F0}%");

                SyncOrRebuildExtraBlendShapeList(comp);

                // Tab 3
                RefreshBackendSection(comp);
            }
            finally
            {
                _suppressCallbacks = false;
            }
        }

        private void RefreshDiagnostics(SpsSocketTugComponent comp)
        {
            SpsTugDiagnostics diag;
            try
            {
                diag = SpsTugValidator.Validate(comp);
            }
            catch (Exception e)
            {
                diag = new SpsTugDiagnostics();
                diag.Error(T("校验失败：", "検証エラー：", "Validation failed: ", "검증 실패: ") + e.Message);
            }

            var hasImportIssue = comp.stretchMask != null && TryInspectMaskImport(comp.stretchMask, out var sRgb, out var compTex, out var mip) && (sRgb || compTex || mip);
            var meshUnreadable = comp.targetMesh != null && comp.targetMesh.sharedMesh != null && !comp.targetMesh.sharedMesh.isReadable;

            _statusPill.RemoveFromClassList("sps-status-ready");
            _statusPill.RemoveFromClassList("sps-status-warn");
            _statusPill.RemoveFromClassList("sps-status-error");

            if (diag.HasErrors)
            {
                _statusPill.text = T("● 待修复", "● 要修正", "● Needs Fix", "● 수정 필요");
                _statusPill.AddToClassList("sps-status-error");
            }
            else if (diag.Warnings.Count > 0 || hasImportIssue)
            {
                _statusPill.text = T("● 可构建 · 有建议", "● 準備OK・推奨あり", "● Ready · Tips", "● 준비됨 · 권장사항");
                _statusPill.AddToClassList("sps-status-warn");
            }
            else
            {
                _statusPill.text = T("● 已就绪", "● 準備完了", "● Ready", "● 준비 완료");
                _statusPill.AddToClassList("sps-status-ready");
            }

            _heroSub.text = DescribeActiveEngineSummary(comp);

            // 紧凑告警条 + 一键修复按钮
            _alertActions.Clear();
            var messages = new List<string>();
            if (targets.Length > 1)
            {
                messages.Add(T(
                    $"多选编辑中（共 {targets.Length} 个组件），参数修改将同步应用。",
                    $"複数選択中（{targets.Length} 件）：変更はすべてに同時適用されます。",
                    $"Multi-editing {targets.Length} components.",
                    $"{targets.Length}개 컴포넌트 동시 편집 중입니다."));
            }
            foreach (var err in diag.Errors) messages.Add("✗ " + err);
            foreach (var warn in diag.Warnings) messages.Add("! " + warn);
            if (hasImportIssue && diag.Warnings.Count == 0)
            {
                messages.Add(T(
                    "i 遮罩贴图开启了 sRGB / 压缩 / Mipmap，建议点击下方按钮一键优化导入设置。",
                    "i マスク画像で sRGB / 圧縮 / Mipmap が有効です。下のボタンで最適化を推奨します。",
                    "i Mask texture has sRGB / Compression / Mipmap enabled. Click below to optimize.",
                    "i 마스크 텍스처에 sRGB / 압축 / Mipmap이 켜져 있습니다. 아래 버튼으로 최적화하세요."));
            }

            if (messages.Count == 0)
            {
                _alertBox.AddToClassList("sps-hidden");
                return;
            }

            _alertBox.RemoveFromClassList("sps-hidden");
            _alertBox.RemoveFromClassList("sps-alert-error");
            _alertBox.RemoveFromClassList("sps-alert-warn");
            _alertBox.RemoveFromClassList("sps-alert-info");
            _alertBox.AddToClassList(diag.HasErrors ? "sps-alert-error" : (diag.Warnings.Count > 0 ? "sps-alert-warn" : "sps-alert-info"));
            _alertText.text = string.Join("\n", messages);

            if (comp.targetMesh == null)
                AddAlertAction(T("自动找 Body", "Body 自動検索", "Auto Body", "Body 자동 찾기"), AutoLocateBody);
            if (SpsTugSocketResolver.ResolveSocketComponent(comp) == null)
                AddAlertAction(T("选择 Socket ▾", "Socket 選択 ▾", "Pick Socket ▾", "소켓 선택 ▾"), () => ShowSocketMenu(comp));
            if (meshUnreadable)
                AddAlertAction(T("开启 Read/Write", "Read/Write 有効化", "Enable Read/Write", "Read/Write 켜기"), () => FixMeshReadWrite(comp.targetMesh.sharedMesh), true);
            if (hasImportIssue)
                AddAlertAction(T("优化贴图导入", "インポート最適化", "Optimize Mask Import", "마스크 임포트 최적화"), OptimizeMaskImport);
        }

        private void AddAlertAction(string text, Action onClick, bool primary = false)
        {
            var btn = new Button(onClick) { text = text };
            btn.AddToClassList(primary ? "sps-btn-primary" : "sps-btn");
            btn.style.marginLeft = 0;
            btn.style.marginRight = 5;
            btn.style.marginBottom = 2;
            btn.style.height = 22;
            _alertActions.Add(btn);
        }

        private void RefreshMeshAndSubmesh(SpsSocketTugComponent comp)
        {
            var smr = comp.targetMesh;
            var mesh = smr != null ? smr.sharedMesh : null;
            if (mesh == null)
            {
                _meshMetaLabel.text = T("未指定", "未設定", "Unassigned", "미지정");
                _submeshRow.AddToClassList("sps-hidden");
                return;
            }

            _meshMetaLabel.text = T(
                $"{mesh.name} · {mesh.vertexCount:N0} 顶点 · {mesh.blendShapeCount} 形态键",
                $"{mesh.name} · {mesh.vertexCount:N0} 頂点 · {mesh.blendShapeCount} SK",
                $"{mesh.name} · {mesh.vertexCount:N0} verts · {mesh.blendShapeCount} shapes",
                $"{mesh.name} · {mesh.vertexCount:N0} 정점 · {mesh.blendShapeCount} 셰이프");

            if (mesh.subMeshCount <= 1)
            {
                _submeshRow.AddToClassList("sps-hidden");
                return;
            }

            _submeshRow.RemoveFromClassList("sps-hidden");
            var tess = comp.tessellation ?? new SpsTugTessellationSettings();
            var isAuto = tess.autoDetectSubmeshIndex;
            _submeshAutoBtn.EnableInClassList("sps-seg-btn--active", isAuto);
            _submeshManualBtn.EnableInClassList("sps-seg-btn--active", !isAuto);
            _submeshDropdown.EnableInClassList("sps-hidden", isAuto);

            var mats = smr.sharedMaterials;
            var choices = new List<string>(mesh.subMeshCount);
            for (var i = 0; i < mesh.subMeshCount; i++)
            {
                var matName = mats != null && i < mats.Length && mats[i] != null
                    ? mats[i].name
                    : T("<空材质>", "<なし>", "<None>", "<없음>");
                var tris = mesh.GetIndexCount(i) / 3u;
                choices.Add(T($"[{i}] {matName}（{tris:N0} 面）", $"[{i}] {matName}（{tris:N0} 三角形）", $"[{i}] {matName} ({tris:N0} tris)", $"[{i}] {matName} ({tris:N0} 삼각형)"));
            }

            _submeshDropdown.choices = choices;
            _submeshDropdown.index = Mathf.Clamp(tess.manualSubmeshIndex, 0, choices.Count - 1);
        }

        private void RefreshMaskThumb(SpsSocketTugComponent comp)
        {
            var isRgba = comp.maskChannelMode == SpsTugMaskChannelMode.FourChannelRGBA;
            _maskChanSeg?.EnableInClassList("sps-hidden", !isRgba);
            if (!isRgba) _maskChannelView = MaskChannelPreviewElement.ChannelView.All;

            for (var i = 0; i < 4; i++)
            {
                _maskChanBtns[i]?.EnableInClassList("sps-seg-btn--active", i == (int)_maskChannelView);
            }

            _maskThumb.SetMask(comp.stretchMask, comp.maskChannelMode, _maskChannelView);

            if (comp.stretchMask == null)
            {
                _maskMetaLabel.text = T("未指定", "未設定", "Unassigned", "미지정");
            }
            else
            {
                var modeTxt = isRgba ? "RGBA" : T("黑白灰度", "グレースケール", "Grayscale", "흑백");
                _maskMetaLabel.text = $"{comp.stretchMask.width}×{comp.stretchMask.height} · {modeTxt}";
            }
        }

        private void RefreshBackendSection(SpsSocketTugComponent comp)
        {
            var mode = comp.backendMode;
            var isAutoFamily = mode == SpsTugBackendMode.Auto || mode == SpsTugBackendMode.AutoAggressive;

            _modeCards[0].EnableInClassList("sps-mode-card--active", isAutoFamily);
            _modeCards[1].EnableInClassList("sps-mode-card--active", mode == SpsTugBackendMode.BuildTimeSubdivBlendShape);
            _modeCards[2].EnableInClassList("sps-mode-card--active", mode == SpsTugBackendMode.GpuShaderTessellation);
            _modeCards[3].EnableInClassList("sps-mode-card--active", mode == SpsTugBackendMode.ProceduralBonePhysBone);

            _tgAutoAggressive.EnableInClassList("sps-hidden", !isAutoFamily);
            _tgAutoAggressive.SetValueWithoutNotify(mode == SpsTugBackendMode.AutoAggressive);

            var effective = ResolveEffectiveBackend(comp, out var compatHint);
            _backendInfoBanner.text = compatHint;

            var showCpuSubdiv = effective == SpsTugBackendMode.BuildTimeSubdivBlendShape ||
                                effective == SpsTugBackendMode.ProceduralBonePhysBone;
            _pathBCard.EnableInClassList("sps-hidden", !showCpuSubdiv);
            _pathACard.EnableInClassList("sps-hidden", effective != SpsTugBackendMode.GpuShaderTessellation);
            _pathCCard.EnableInClassList("sps-hidden", effective != SpsTugBackendMode.ProceduralBonePhysBone);

            var tess = comp.tessellation ?? new SpsTugTessellationSettings();
            var lv = Mathf.Clamp(tess.buildTimeSubdivLevels, 0, 3);
            for (var i = 0; i < 4; i++)
            {
                _subdivLevelBtns[i]?.EnableInClassList("sps-seg-btn--active", i == lv);
            }

            var manualTargetLv = lv > 0 ? lv : 1;
            if (_preSubdivNowBtn != null)
            {
                _preSubdivNowBtn.text = T(
                    $"提前生成细分网格 ({manualTargetLv} 阶)",
                    $"事前細分化メッシュ生成 ({manualTargetLv}段階)",
                    $"Pre-Subdivide Mesh (Lv {manualTargetLv})",
                    $"세분화 메시 미리 생성 ({manualTargetLv}단계)");
                var canRun = comp.targetMesh != null && comp.targetMesh.sharedMesh != null && comp.stretchMask != null;
                _preSubdivNowBtn.SetEnabled(canRun);
            }

            var hasPreSubdiv = tess.preSubdividedOriginalMesh != null &&
                               comp.targetMesh != null &&
                               comp.targetMesh.sharedMesh == tess.preSubdividedMeshAsset;
            _restoreOrigMeshBtn?.EnableInClassList("sps-hidden", tess.preSubdividedOriginalMesh == null);

            var shapeCount = comp.targetMesh != null && comp.targetMesh.sharedMesh != null
                ? comp.targetMesh.sharedMesh.blendShapeCount
                : 0;
            if (hasPreSubdiv)
            {
                var origV = tess.preSubdividedOriginalMesh.vertexCount;
                var newV = tess.preSubdividedMeshAsset.vertexCount;
                _pathBSubdivNote.text = T(
                    $"✓ 预细分已生效（{origV:N0} → {newV:N0} 顶点）",
                    $"✓ 事前細分化適用済（{origV:N0} → {newV:N0} 頂点）",
                    $"✓ Pre-subdivided ({origV:N0} → {newV:N0} verts)",
                    $"✓ 사전 세분화 적용됨 ({origV:N0} → {newV:N0} 정점)");
                _pathBSubdivNote.RemoveFromClassList("sps-hidden");
            }
            else if (shapeCount > 60)
            {
                _pathBSubdivNote.text = T(
                    $"⚠ 形态键 {shapeCount} 个（>60），请点上方「提前生成细分网格」",
                    $"⚠ SK {shapeCount}個 (>60) のため「事前細分化メッシュ生成」を推奨",
                    $"⚠ {shapeCount} BlendShapes (>60): use Pre-Subdivide Mesh above",
                    $"⚠ 블렌드셰이프 {shapeCount}개 (>60): 위 사전 세분화 버튼 권장");
                _pathBSubdivNote.RemoveFromClassList("sps-hidden");
            }
            else
            {
                _pathBSubdivNote.AddToClassList("sps-hidden");
            }

            SetSlider(_slMaxTess, _lbMaxTess, tess.maxTessellationFactor, v => $"{v:F1}x");
            SetSlider(_slPhong, _lbPhong, tess.phongSmoothing, v => $"{v * 100f:F0}%");
            _tgSyncOutline.SetValueWithoutNotify(tess.syncOutlinePass);
            _tgSyncShadow.SetValueWithoutNotify(tess.syncShadowCasterPass);

            var pb = comp.physBone ?? new SpsTugPhysBoneSettings();
            SetSlider(_slPbPull, _lbPbPull, pb.pull, v => $"{v:F2}");
            SetSlider(_slPbSpring, _lbPbSpring, pb.spring, v => $"{v:F2}");
            SetSlider(_slPbStiff, _lbPbStiff, pb.stiffness, v => $"{v:F2}");
            SetSlider(_slPbImmobile, _lbPbImmobile, pb.immobile, v => $"{v:F2}");
            _tgFourWayTilt.SetValueWithoutNotify(pb.enableFourWayContactTilt);
            _tiltAngleWrap.EnableInClassList("sps-hidden", !pb.enableFourWayContactTilt);
            SetSlider(_slMaxTilt, _lbMaxTilt, pb.maxTiltAngle, v => $"{v:F0}°");

            var isRgba = comp.maskChannelMode == SpsTugMaskChannelMode.FourChannelRGBA;
            _maskSingleBtn.EnableInClassList("sps-seg-btn--active", !isRgba);
            _maskRgbaBtn.EnableInClassList("sps-seg-btn--active", isRgba);
            _maskModeDesc?.AddToClassList("sps-hidden");
        }

    }
}
