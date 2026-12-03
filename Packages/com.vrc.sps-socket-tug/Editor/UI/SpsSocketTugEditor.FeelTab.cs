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
        // Tab 1: 牵引设置（全模块可折叠：示意图 / 范围与形状 / 联动形态键 / 粘连与回弹 / 进阶）
        // ==================================================================

        private VisualElement BuildFeelCurveTab()
        {
            var page = new VisualElement();

            // ---- 折叠模块 1：可视化示意图 ----
            page.Add(CreateCollapsibleCard(
                T("阶段与曲线示意图", "段階・カーブ図解", "Lifecycle & Curves", "단계 및 곡선 도식"),
                FoldDiagramsPrefKey, true, out var diagBody));

            var lifeBox = new VisualElement();
            lifeBox.AddToClassList("sps-diagram-box");
            var lifeTitle = new Label(T(
                "拔出阶段（深入 ← 入口 0mm → 拔出）",
                "引き抜き段階（奥 ← 入口 0mm → 引き抜き）",
                "Pull Axis (Deep ← Entry 0mm → Out)",
                "단계 축 (깊숙이 ← 입구 0mm → 바깥)"));
            lifeTitle.AddToClassList("sps-diagram-title");
            _lifecycleDiagram = new PullLifecycleDiagram();

            var legend1 = new VisualElement();
            legend1.AddToClassList("sps-legend-row");
            legend1.Add(SpsTugUIBind.CreateLegendDot(new Color(0.26f, 0.82f, 1f), T("激活", "有効化", "Arm", "활성화")));
            legend1.Add(SpsTugUIBind.CreateLegendDot(new Color(1f, 0.78f, 0.24f), T("起牵", "開始", "Start", "시작")));
            legend1.Add(SpsTugUIBind.CreateLegendDot(new Color(1f, 0.94f, 0.45f), T("预览", "現在値", "Preview", "미리보기")));

            lifeBox.Add(lifeTitle);
            lifeBox.Add(_lifecycleDiagram);
            lifeBox.Add(legend1);
            diagBody.Add(lifeBox);

            var curveBox = new VisualElement();
            curveBox.AddToClassList("sps-diagram-box");
            curveBox.style.marginBottom = 0;
            var curveHeader = new VisualElement();
            curveHeader.AddToClassList("sps-row-spread");
            var ctLeft = new Label(T("牵引轮廓", "牽引プロファイル", "Stretch Profile", "견인 형태"));
            ctLeft.AddToClassList("sps-diagram-title");
            var ctRight = new Label(T("回弹波形", "弾き戻し波形", "Snap Bounce", "반동 파형"));
            ctRight.AddToClassList("sps-diagram-title");
            curveHeader.Add(ctLeft);
            curveHeader.Add(ctRight);
            _curvesDiagram = new CurveAndBounceDiagram();
            curveBox.Add(curveHeader);
            curveBox.Add(_curvesDiagram);
            diagBody.Add(curveBox);

            // ---- 折叠模块 2：牵引范围与形状 ----
            page.Add(CreateCollapsibleCard(
                T("牵引范围与形状", "牽引範囲と形状", "Range & Shape", "견인 범위 및 형태"),
                FoldGeoPrefKey, true, out var geoCard));

            geoCard.Add(CreateBoundFloatSlider(
                T("最大牵引距离", "最大牽引距離", "Max Stretch Length", "최대 견인 길이"),
                T("皮肤向外拉伸的最大长度（到达「脱钩极限位置」时恰好达到此值）", "皮膚が外へ伸びる最大長（「脱離限界位置」到達時にちょうど100%になります）", "Maximum outward stretch length (reaches 100% at the Snap Release Limit below)", "피부가 바깥으로 늘어나는 최대 길이 ('탈착 한계 위치' 도달 시 100%)"),
                "geometry.maxPullDistance", 0.005f, 0.15f, v => $"{v * 1000f:F1} mm", out _slMaxPull, out _lbMaxPull));
            geoCard.Add(CreateBoundFloatSlider(
                T("脱钩极限位置", "脱離限界位置", "Snap Release Limit", "탈착 한계 위치"),
                T("拔出超过此位置时变形达到满值并立即脱钩回弹（对应 Scene 视图的红色圆环）", "この位置を超えると100%変形から即座に弾き戻ります（Sceneの赤リング）", "Depth where stretch peaks at 100% and immediately snaps back (red ring in Scene View)", "이 위치를 넘으면 최대 변형 후 즉시 튕겨 복귀합니다 (Scene 빨간 링)"),
                "geometry.snapReleaseDepth", -0.02f, 0.15f, SpsTugL10n.FormatSignedMm, out _slSnapRelease, out _lbSnapRelease));
            geoCard.Add(CreateBoundFloatSlider(
                T("开始牵引位置", "牽引開始位置", "Stretch Start Depth", "견인 시작 위치"),
                T("拔出经过此深度时开始带出皮肤，负值表示在入口内提前带出", "この深さを過ぎると皮膚を引き連れ始めます（負値＝入口内部から開始）", "Depth where stretching begins (negative starts inside the socket)", "이 깊이를 지나면 피부를 따라 끌어내기 시작합니다 (음수는 입구 내부)"),
                "geometry.pullStartDepth", -0.08f, 0.02f, SpsTugL10n.FormatSignedMm, out _slPullStart, out _lbPullStart));
            geoCard.Add(CreateBoundFloatSlider(
                T("激活插入深度", "有効化挿入深度", "Arm Insert Depth", "활성화 삽입 깊이"),
                T("必须先深入超过此深度，拔出时才会触发牵引（防止表面轻蹭误触发）", "この深さまで挿入された場合のみ引き抜き時に作動します（誤発動防止）", "Plug must insert deeper than this to arm deformation (prevents surface misfires)", "이 깊이 이상 삽입되어야 빼낼 때 작동합니다 (표면 스침 오작동 방지)"),
                "geometry.latchEnterDepth", -0.15f, -0.005f, v => $"{v * 1000f:F1} mm", out _slLatchEnter, out _lbLatchEnter));
            geoCard.Add(CreateBoundFloatSlider(
                T("牵引集中度", "牽引集中度", "Falloff Power", "견인 집중도"),
                T("越大越集中于入口内圈，越小越平缓带动大片皮肤", "大きいほど入口付近が尖り、小さいほど広範囲を滑らかに引きます", "Higher focuses stretch near the rim; lower stretches a wider area smoothly", "클수록 입구 안쪽에 집중되고, 작을수록 넓은 피부를 부드럽게 변형합니다"),
                "geometry.falloffPower", 0.4f, 4.0f, v => $"{v:F2}", out _slFalloff, out _lbFalloff));

            // ---- 折叠模块 3：联动形态键 ----
            page.Add(CreateCollapsibleCard(
                T("联动形态键", "連動シェイプキー", "Linked BlendShapes", "연동 블렌드셰이프"),
                FoldExtraPrefKey, true, out var extraCard));

            var addBtn = new Button(AddExtraBlendShapeEntry)
            {
                text = T("+ 添加形态键", "+ シェイプキー追加", "+ Add BlendShape", "+ 블렌드셰이프 추가")
            };
            addBtn.AddToClassList("sps-btn");
            addBtn.style.marginLeft = 0;
            addBtn.style.marginBottom = 6;
            extraCard.Add(addBtn);

            _extraListContainer = new VisualElement();
            extraCard.Add(_extraListContainer);

            // ---- 折叠模块 4：粘连、速度与回弹 ----
            page.Add(CreateCollapsibleCard(
                T("粘连、速度与回弹", "粘着・速度・弾き戻し", "Adhesion, Velocity & Snap", "점착 · 속도 및 반동"),
                FoldDynPrefKey, true, out var dynCard));

            _tgInternalDrag = CreateBoundToggle(
                T("深处粘连牵引", "内部粘着牽引", "Deep Adhesion Hold", "내부 점착 견인"),
                T("插入深处（如 80%）只要开始往外拔即触发牵引并保持，中途停顿不回落；推回内部、越过脱钩极限或关闭总开关时释放", "奥に挿入中でも外へ引き始めた瞬間に牽引を維持し、止まっても戻りません。押し戻し・限界突破・スイッチOFFで解除されます", "When inserted deep, pulling outward immediately engages and holds stretch even through pauses; releases on push-in, snap limit, or toggle OFF", "깊숙이 삽입된 상태에서도 바깥으로 빼기 시작하면 즉시 견인을 유지합니다. 다시 밀어 넣거나 한계 도달·스위치 OFF 시 해제됩니다"),
                "dynamics.enableInternalDrag");
            dynCard.Add(_tgInternalDrag);

            _internalDragGroup = new VisualElement();
            _internalDragGroup.style.marginTop = 4;
            _internalDragGroup.Add(CreateBoundFloatSlider(
                T("粘连保持幅度", "粘着保持強度", "Adhesion Hold Strength", "점착 유지 강도"),
                T("深处往外拔触发粘连时保持的最小牵引比例（接近极限时平滑升至 100%）", "奥で引き始めた際に維持する最小牽引率（限界に近づくと滑らかに100%へ到達）", "Minimum stretch held during deep outward pull (ramps smoothly to 100% near snap limit)", "깊은 곳에서 당길 때 유지되는 최소 견인 비율 (한계 부근에서 100%까지 증가)"),
                "dynamics.internalDragStrength", 0.1f, 1f, v => $"{v * 100f:F0}%", out _slInternalDragStrength, out _lbInternalDragStrength));
            _internalDragGroup.Add(CreateBoundFloatSlider(
                T("外拔触发速度", "外引き発動速度", "Pull-Out Trigger Speed", "외부 당김 감지 속도"),
                T("向外拔出速度超过该值即触发粘连（越小越灵敏）", "この速度以上で外へ引くと粘着発動（小さいほど敏感）", "Outward speed needed to engage adhesion (lower = more sensitive)", "이 속도 이상으로 바깥으로 빼면 점착 작동 (작을수록 민감)"),
                "dynamics.internalDragTriggerVelocity", 0.005f, 0.20f, v => $"{v:F3} m/s", out _slInternalDragVel, out _lbInternalDragVel));
            _internalDragGroup.Add(CreateBoundFloatSlider(
                T("触发过渡时长", "粘着発動フェード", "Adhesion Engage Blend", "점착 시작 전환"),
                T("开始外拔进入粘连牵引时的平滑过渡时间", "粘着牽引へ移行する際のフェード時間", "Smooth blend duration when engaging deep adhesion", "내부 점착이 시작될 때의 부드러운 전환 시간"),
                "dynamics.internalDragBlendDuration", 0.02f, 0.40f, SpsTugL10n.FormatSeconds, out _slInternalDragBlend, out _lbInternalDragBlend));
            _internalDragGroup.Add(CreateBoundFloatSlider(
                T("内推回落缓动", "押し戻し緩和時間", "Push-In Ease-Out", "내부 밀기 완화 시간"),
                T("粘连状态下向内推回时的缓动回缩时间（越大越柔和跟手；支持被脱钩回弹 0 延迟抢占，绝不拖慢极限归位）", "粘着状態から押し戻す際の緩和フェード時間（大きいほど滑らか。限界弾き戻しは0遅延で割り込み可能）", "Cushioned ease-out duration when pushing back inward from adhesion (preempted instantly by snap-back)", "점착 상태에서 안으로 밀어 넣을 때 부드럽게 풀리는 시간 (한계 반동 시 즉시 인터럽트됨)"),
                "dynamics.internalDragReleaseDuration", 0.05f, 0.80f, SpsTugL10n.FormatSeconds, out _slInternalDragRelease, out _lbInternalDragRelease));
            dynCard.Add(_internalDragGroup);

            var divDrag = new VisualElement();
            divDrag.AddToClassList("sps-divider");
            dynCard.Add(divDrag);

            _tgVelocityFriction = CreateBoundToggle(
                T("推入微陷与快拔增益", "押し込み凹み・高速加算", "Push-In Dip & Fast-Pull Boost", "삽입 오목 및 빠른 당김 가속"),
                T("推入时皮肤轻微内陷，快速拔出时叠加额外伸长", "押し込み時に少し凹み、速く抜くと追加で伸びます", "Subtle inward dip on push-in and extra stretch on fast pull", "밀어 넣을 때 살짝 들어가고 빠르게 뺄 때 추가로 늘어납니다"),
                "dynamics.enableVelocityFriction");
            dynCard.Add(_tgVelocityFriction);

            _velocityGroup = new VisualElement();
            _velocityGroup.style.marginTop = 4;
            _velocityGroup.Add(CreateBoundFloatSlider(
                T("推入内陷幅度", "押し込み凹み強度", "Push-In Dip Strength", "삽입 오목 강도"),
                T("向内推进时皮肤随之轻微凹陷的程度", "押し込み時の凹み具合", "How much skin dips inward during push-in", "안으로 밀 때 피부가 따라 들어가는 정도"),
                "dynamics.pushInStrength", 0f, 1f, v => $"{v * 100f:F0}%", out _slPushIn, out _lbPushIn));
            _velocityGroup.Add(CreateBoundFloatSlider(
                T("快拔额外伸长", "高速引き加算距離", "Fast-Pull Extra Length", "빠른 당김 추가 길이"),
                T("快速拔出时叠加的额外伸长距离", "素早く抜いた時に上乗せされる伸び量", "Extra stretch added when pulling out rapidly", "빠르게 당길 때 더해지는 추가 길이"),
                "dynamics.velocityPullBoost", 0f, 0.06f, v => $"{v * 1000f:F1} mm", out _slVelBoost, out _lbVelBoost));
            _velocityGroup.Add(CreateBoundFloatSlider(
                T("速度响应平滑", "速度スムージング", "Velocity Smoothing", "속도 반응 부드러움"),
                T("数值越大过渡越平滑，越小响应越跟手", "大きいほど滑らか、小さいほど即応します", "Higher is smoother; lower reacts faster", "클수록 부드럽고 작을수록 즉각 반응합니다"),
                "dynamics.velocitySmoothing", 0.02f, 0.5f, SpsTugL10n.FormatSeconds, out _slVelSmooth, out _lbVelSmooth));
            dynCard.Add(_velocityGroup);

            var div = new VisualElement();
            div.AddToClassList("sps-divider");
            dynCard.Add(div);

            dynCard.Add(CreateBoundFloatSlider(
                T("脱钩回弹耗时", "弾き戻し時間", "Snap-Back Duration", "탄성 복귀 시간"),
                T("越过脱钩极限位置脱离后，皮肤弹回原位的时间", "限界を超えて外れた後、元に戻るまでの時間", "Time for skin to snap back after crossing Snap Release Limit", "탈착 한계를 넘어 분리된 뒤 원래 위치로 돌아오는 시간"),
                "dynamics.snapBackDuration", 0.03f, 0.40f, SpsTugL10n.FormatSeconds, out _slSnapDur, out _lbSnapDur));
            dynCard.Add(CreateBoundFloatSlider(
                T("回弹过冲幅度", "弾きオーバーシュート", "Bounce Overshoot", "반동 과충격 크기"),
                T("弹回原位时的向内过冲抖动幅度（0% = 平滑归位）", "戻った際の内側への揺れ戻り（0% = 揺れなし）", "Inward jelly overshoot when snapping back (0% = clean stop)", "복귀 시 안쪽으로 튕기는 반동 크기 (0% = 깔끔하게 정지)"),
                "dynamics.snapOvershootBounce", 0f, 0.8f, v => $"{v * 100f:F0}%", out _slSnapBounce, out _lbSnapBounce));

            // ---- 折叠模块 5：进阶设置 ----
            page.Add(CreateCollapsibleCard(
                T("进阶：粗细与轴向", "詳細：太さ補正と軸設定", "Advanced: Radius & Axis", "고급: 굵기 및 축 설정"),
                FoldAdvPrefKey, false, out var fold));

            _tgScaleByRadius = CreateBoundToggle(
                T("按物体粗细缩放牵引", "Plug 太さ連動スケール", "Scale Stretch by Plug Radius", "Plug 굵기 비례 스케일"),
                T("避免较细物体触发过大的牵引形变", "細いオブジェクトで過剰に伸びるのを防ぎます", "Prevents very thin plugs from over-stretching", "매우 가는 물체에 과도하게 늘어나는 것을 방지합니다"),
                "geometry.scaleByPlugRadius");
            fold.Add(_tgScaleByRadius);
            _refRadiusRow = CreateBoundFloatSlider(
                T("标准参考半径", "基準 Plug 半径", "Reference Plug Radius", "기준 Plug 반경"),
                T("达到 100% 设定牵引幅度所对应的物体半径", "100% の牽引幅となる標準 Plug 半径", "Plug radius corresponding to 100% configured stretch", "100% 견인 강도에 해당하는 기준 Plug 반경"),
                "geometry.referencePlugRadius", 0.005f, 0.08f, v => $"{v * 1000f:F1} mm", out _slRefRadius, out _lbRefRadius);
            fold.Add(_refRadiusRow);

            var div2 = new VisualElement();
            div2.AddToClassList("sps-divider");
            fold.Add(div2);

            _tgAutoPolarity = CreateBoundToggle(
                T("自动识别向外轴向", "外向き軸を自動判定", "Auto-Detect Outward Axis", "바깥 축 자동 감지"),
                T("自动避免插槽旋转 180° 导致的反向内凹", "ソケットの180°反転による逆変形を自動補正します", "Prevents inverted stretching when socket faces inward", "소켓 반전으로 인한 역방향 변형을 자동으로 방지합니다"),
                "geometry.autoDetectAxisPolarity");
            _tgInvertAxis = CreateBoundToggle(
                T("反转牵引方向", "牽引方向を反転", "Invert Stretch Axis", "견인 방향 반전"),
                T("若预览或实际牵引方向相反，勾选此项翻转", "プレビューや実際の方向が逆の場合にチェックしてください", "Flip the outward axis if stretched inward", "미리보기나 실제 방향이 반대라면 체크하세요"),
                "geometry.invertOutwardAxis");
            _tgOverrideAxis = CreateBoundToggle(
                T("手动偏移原点与轴向", "原点と軸を手動設定", "Manual Origin & Axis", "원점 및 축 수동 설정"),
                T("自定义局部空间偏移与向外方向向量", "ローカル空間の原点オフセットと軸を手動指定します", "Manually specify local-space origin offset and outward vector", "로컬 공간의 원점 오프셋과 바깥 축을 직접 지정합니다"),
                "geometry.overrideSocketAxis");
            fold.Add(_tgAutoPolarity);
            fold.Add(_tgInvertAxis);
            fold.Add(_tgOverrideAxis);

            _overrideAxisGroup = new VisualElement();
            _vfOriginOffset = new Vector3Field(T("原点偏移", "原点オフセット", "Origin Offset", "원점 오프셋"));
            _vfOriginOffset.RegisterValueChangedCallback(evt =>
            {
                if (!_suppressCallbacks) ApplyVector3ToAll("geometry.localOriginOffset", evt.newValue);
            });
            _vfOutwardAxis = new Vector3Field(T("向外轴向", "外向き軸", "Outward Axis", "바깥 축"));
            _vfOutwardAxis.RegisterValueChangedCallback(evt =>
            {
                if (!_suppressCallbacks) ApplyVector3ToAll("geometry.localOutwardAxis", evt.newValue);
            });
            _overrideAxisGroup.Add(_vfOriginOffset);
            _overrideAxisGroup.Add(_vfOutwardAxis);
            fold.Add(_overrideAxisGroup);

            return page;
        }

    }
}
