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
        // Tab 3: 变形模式（2×2 模式卡片 + 对应参数 + 遮罩格式）
        // ==================================================================

        private VisualElement BuildBackendTab()
        {
            var page = new VisualElement();

            // ---- 卡片 1：2x2 实现方式 ----
            var modeCard = CreateCard(T("变形实现方式", "変形方式", "Deformation Backend", "변형 방식"));

            var grid = new VisualElement();
            grid.AddToClassList("sps-mode-grid");

            _modeCards[0] = CreateModeCard(
                T("自动选择 (推荐)", "自動選択 (推奨)", "Auto (Recommended)", "자동 선택 (권장)"),
                T("按材质自动匹配方案", "マテリアル自動判定", "Matches shader automatically", "머티리얼 자동 매칭"),
                SpsTugBackendMode.Auto);
            _modeCards[1] = CreateModeCard(
                T("形态键变形", "シェイプキー変形", "BlendShape", "블렌드셰이프 변형"),
                T("不改材质，全着色器兼容", "マテリアル非改変", "Zero material changes", "머티리얼 변경 없음"),
                SpsTugBackendMode.BuildTimeSubdivBlendShape);
            _modeCards[2] = CreateModeCard(
                T("GPU 实时细分", "GPU リアルタイム細分化", "GPU Tessellation", "GPU 실시간 세분화"),
                T("同源支持 lilToon / Poiyomi", "lilToon / Poiyomi 対応", "lilToon / Poiyomi DX11 tess", "lilToon / Poiyomi 지원"),
                SpsTugBackendMode.GpuShaderTessellation);
            _modeCards[3] = CreateModeCard(
                T("动骨物理回弹", "PhysBone 物理揺れ", "Procedural PhysBone", "PhysBone 물리 반동"),
                T("生成 PhysBone 物理晃动", "PhysBone 物理弾性", "Procedural PhysBone", "PhysBone 물리 반동"),
                SpsTugBackendMode.ProceduralBonePhysBone);

            for (var i = 0; i < 4; i++) grid.Add(_modeCards[i]);
            modeCard.Add(grid);

            _tgAutoAggressive = new Toggle(T(
                "优先使用 GPU 细分（lilToon / Poiyomi）",
                "GPU 細分化を優先（lilToon / Poiyomi）",
                "Prefer GPU Tessellation (lilToon / Poiyomi)",
                "GPU 세분화 우선 사용 (lilToon / Poiyomi)"))
            {
                tooltip = T(
                    "识别到 lilToon 或 Poiyomi 材质时自动走同源 GPU 曲面细分，失败时自动回退为形态键变形",
                    "lilToon / Poiyomi を検出時に同源 GPU 細分化を使用し、失敗時は自動でシェイプキーにフォールバック",
                    "Automatically uses same-source GPU tessellation on lilToon/Poiyomi with safe fallback",
                    "lilToon / Poiyomi 감지 시 동원 GPU 세분화를 우선 사용하며 실패 시 안전하게 폴백합니다")
            };
            _tgAutoAggressive.style.marginTop = 2;
            _tgAutoAggressive.RegisterValueChangedCallback(evt =>
            {
                if (_suppressCallbacks) return;
                SetBackendMode(evt.newValue ? SpsTugBackendMode.AutoAggressive : SpsTugBackendMode.Auto);
            });
            modeCard.Add(_tgAutoAggressive);

            _backendInfoBanner = new Label();
            _backendInfoBanner.AddToClassList("sps-hint-badge");
            modeCard.Add(_backendInfoBanner);

            page.Add(modeCard);

            // ---- 动态卡片 A：网格局部预细分（形态键 & 动骨模式均可用） ----
            _pathBCard = CreateCard(T("网格局部预细分（形态键 / 动骨通用）", "ローカル事前細分化（シェイプキー / PhysBone共通）", "Local Pre-Subdivision (BlendShape / PhysBone)", "국소 사전 세분화 (블렌드셰이프 / PhysBone 공용)"));
            var subdivHeader = CreateSlotHeader(
                T("细分阶数", "細分化レベル", "Subdivision Level", "세분화 단계"),
                T("1阶=×4 · 2阶=×16 · 3阶=×64", "Lv1=×4 · Lv2=×16 · Lv3=×64", "Lv1=×4 · Lv2=×16 · Lv3=×64", "1단계=×4 · 2단계=×16 · 3단계=×64"));
            _pathBCard.Add(subdivHeader);

            var subdivSeg = new VisualElement();
            subdivSeg.AddToClassList("sps-seg-group");
            string[] lvLabels =
            {
                T("关闭", "オフ", "Off", "끄기"),
                T("1 阶", "1 段階", "Lv 1", "1 단계"),
                T("2 阶", "2 段階", "Lv 2", "2 단계"),
                T("3 阶", "3 段階", "Lv 3", "3 단계")
            };
            for (var i = 0; i < 4; i++)
            {
                var lv = i;
                var btn = new Button(() => ApplyIntToAll("tessellation.buildTimeSubdivLevels", lv)) { text = lvLabels[i] };
                btn.AddToClassList("sps-seg-btn");
                _subdivLevelBtns[i] = btn;
                subdivSeg.Add(btn);
            }
            _pathBCard.Add(subdivSeg);

            var preSubRow = new VisualElement();
            preSubRow.AddToClassList("sps-row");
            preSubRow.style.marginTop = 8;

            _preSubdivNowBtn = new Button(RunManualPreSubdivide)
            {
                text = T("提前生成细分网格", "事前細分化メッシュ生成", "Pre-Subdivide Mesh Now", "세분화 메시 미리 생성"),
                tooltip = T("立即在编辑期按遮罩生成并保存无裂缝局部细分网格资产（保留全部形态键与原始法线），避免上传构建期耗时", "マスク領域を編集時に事前細分化して保存します（全シェイプキー・法線を保持しビルド時間短縮）", "Bake a watertight pre-subdivided mesh asset right now (preserves all BlendShapes & normals, zero upload overhead)", "편집 시 마스크 영역을 미리 세분화해 에셋으로 저장합니다 (블렌드셰이프/법선 유지, 업로드 지연 0)")
            };
            _preSubdivNowBtn.AddToClassList("sps-btn-primary");
            _preSubdivNowBtn.style.flexGrow = 1;

            _restoreOrigMeshBtn = new Button(RunRestoreOriginalMesh)
            {
                text = T("还原原始网格", "元メッシュに戻す", "Restore Original", "원본 메시 복원"),
                tooltip = T("一键切回细分前的原始 FBX 网格", "細分化前の元メッシュにワンクリックで戻します", "Switch back to the original un-subdivided mesh", "세분화 전 원본 메시로 되돌립니다")
            };
            _restoreOrigMeshBtn.AddToClassList("sps-btn");

            preSubRow.Add(_preSubdivNowBtn);
            preSubRow.Add(_restoreOrigMeshBtn);
            _pathBCard.Add(preSubRow);

            _pathBSubdivNote = new Label();
            _pathBSubdivNote.AddToClassList("sps-hint-badge");
            _pathBCard.Add(_pathBSubdivNote);
            page.Add(_pathBCard);

            // ---- 动态卡片 B：GPU 细分设置 ----
            _pathACard = CreateCard(T("GPU 细分与画质同步", "GPU 細分化と描画同期", "GPU Tessellation & Pass Sync", "GPU 세분화 및 패스 동기화"));
            _pathACard.Add(CreateBoundFloatSlider(
                T("细分密度", "細分化倍率", "Tessellation Factor", "세분화 배율"),
                T("DX11 硬件曲面细分倍率（推荐 8x ~ 16x，静止时恒为 1x）", "DX11 テッセレーション倍率（推奨 8x〜16x、静止時は 1x）", "DX11 hardware tessellation multiplier (8x–16x recommended; 1x at rest)", "DX11 테셀레이션 배율 (8x~16x 권장, 정지 시 항상 1x)"),
                "tessellation.maxTessellationFactor", 1f, 24f, v => $"{v:F1}x", out _slMaxTess, out _lbMaxTess));
            _pathACard.Add(CreateBoundFloatSlider(
                T("边缘圆润度", "エッジ滑らかさ (Phong)", "Phong Smoothing", "가장자리 부드러움 (Phong)"),
                T("拉伸前平滑低模多边形折棱（Phong 平滑）", "ローポリの角を滑らかに補間します（Phong 補間）", "Smooths low-poly silhouette creases before stretching", "당기기 전 로우폴리 각짐을 부드럽게 보정합니다"),
                "tessellation.phongSmoothing", 0f, 1f, v => $"{v * 100f:F0}%", out _slPhong, out _lbPhong));
            _tgSyncOutline = CreateBoundToggle(
                T("描边同步变形", "アウトライン同期変形", "Sync Outline Pass", "외곽선 동기 변형"),
                T("让 lilToon / Poiyomi 描边随牵引同步变形，避免描边错位", "lilToon / Poiyomi のアウトラインも一緒に変形させます", "Deform lilToon/Poiyomi outline pass alongside the mesh", "lilToon / Poiyomi 외곽선도 함께 변형하여 어긋남을 방지합니다"),
                "tessellation.syncOutlinePass");
            _tgSyncShadow = CreateBoundToggle(
                T("阴影同步变形", "影（ShadowCaster）同期変形", "Sync ShadowCaster Pass", "그림자 동기 변형"),
                T("让自阴影随牵引后的新轮廓同步变化", "影の輪郭も変形に追従させます", "Keep self-shadows aligned with the stretched silhouette", "그림자 윤곽도 늘어난 형태에 맞춰 동기화합니다"),
                "tessellation.syncShadowCasterPass");
            _pathACard.Add(_tgSyncOutline);
            _pathACard.Add(_tgSyncShadow);

            var cacheRow = new VisualElement();
            cacheRow.AddToClassList("sps-row");
            cacheRow.style.marginTop = 8;

            var clearCacheBtn = new Button(RunClearShaderCache)
            {
                text = T("清理着色器缓存", "シェーダーキャッシュを削除", "Clear Shader Cache", "셰이더 캐시 삭제"),
                tooltip = T(
                    "删除 Assets/Generated/SpsSocketTugCache 下缓存的 lilToon / Poiyomi 同源细分着色器（下次构建时自动重建）",
                    "Assets/Generated/SpsSocketTugCache に保存された lilToon / Poiyomi 細分化キャッシュを削除します（次回ビルド時に自動再生成）",
                    "Delete cached lilToon/Poiyomi tessellated shaders under Assets/Generated/SpsSocketTugCache (regenerated automatically on next build)",
                    "Assets/Generated/SpsSocketTugCache의 lilToon/Poiyomi 세분화 셰이더 캐시를 삭제합니다 (다음 빌드 시 자동 재생성)")
            };
            clearCacheBtn.AddToClassList("sps-btn");
            clearCacheBtn.style.flexGrow = 1;
            cacheRow.Add(clearCacheBtn);
            _pathACard.Add(cacheRow);

            page.Add(_pathACard);

            // ---- 动态卡片 C：动骨 PhysBone 参数 ----
            _pathCCard = CreateCard(T("动骨物理参数", "PhysBone 物理パラメータ", "PhysBone Parameters", "PhysBone 물리 설정"));
            _pathCCard.Add(CreateBoundFloatSlider(T("回弹速度 (Pull)", "戻り速度 (Pull)", "Pull", "복원력 (Pull)"), T("牵引脱离后恢复原位的速度", "元の位置へ戻る速さ", "Return speed to rest pose", "원래 위치로 돌아오는 속도"), "physBone.pull", 0.1f, 1f, v => $"{v:F2}", out _slPbPull, out _lbPbPull));
            _pathCCard.Add(CreateBoundFloatSlider(T("果冻弹性 (Spring)", "弾性 (Spring)", "Spring", "탄성 (Spring)"), T("回弹时的颤动幅度", "戻った際のぷるぷる感", "Jiggle elasticity on snap-back", "복귀 시 출렁임 강도"), "physBone.spring", 0.1f, 1f, v => $"{v:F2}", out _slPbSpring, out _lbPbSpring));
            _pathCCard.Add(CreateBoundFloatSlider(T("形状硬度 (Stiffness)", "硬さ (Stiffness)", "Stiffness", "강성 (Stiffness)"), T("保持原始轮廓的刚度", "元の形を保つ硬さ", "Stiffness preserving original silhouette", "원래 형태를 유지하는 단단함"), "physBone.stiffness", 0f, 1f, v => $"{v:F2}", out _slPbStiff, out _lbPbStiff));
            _pathCCard.Add(CreateBoundFloatSlider(T("防走动误晃 (Immobile)", "移動揺れ抑制 (Immobile)", "Immobile", "이동 흔들림 억제 (Immobile)"), T("抑制日常跑跳引发的多余晃动", "歩行やジャンプ時の不要な揺れを抑制", "Reduces unwanted bounce while walking/jumping", "걷거나 뛸 때 생기는 불필요한 흔들림 억제"), "physBone.immobile", 0f, 1f, v => $"{v:F2}", out _slPbImmobile, out _lbPbImmobile));

            var divPb = new VisualElement();
            divPb.AddToClassList("sps-divider");
            _pathCCard.Add(divPb);

            _tgFourWayTilt = CreateBoundToggle(
                T("斜向拔出自动倾斜", "斜め引き自動チルト", "4-Way Directional Tilt", "사선 당김 자동 기울기"),
                T("侧向拔出时皮肤朝拔出方向偏转（会新增 4 个本地 Contact）", "斜め方向に抜くとその側へ傾きます（ローカル Contact×4 追加）", "Tilts toward off-axis pull direction (adds 4 local Contacts)", "비스듬히 뺄 때 해당 방향으로 기울어집니다 (로컬 Contact 4개 추가)"),
                "physBone.enableFourWayContactTilt");
            _pathCCard.Add(_tgFourWayTilt);

            _tiltAngleWrap = new VisualElement();
            _tiltAngleWrap.style.marginTop = 4;
            _tiltAngleWrap.Add(CreateBoundFloatSlider(
                T("最大倾斜角", "最大チルト角", "Max Tilt Angle", "최대 기울기 각도"),
                T("斜向拔出时允许偏转的最大角度", "斜め引き時の最大傾斜角度", "Maximum tilt angle during angled pull", "사선 당김 시 허용되는 최대 기울기 각도"),
                "physBone.maxTiltAngle", 0f, 45f, v => $"{v:F0}°", out _slMaxTilt, out _lbMaxTilt));
            _pathCCard.Add(_tiltAngleWrap);
            page.Add(_pathCCard);

            // ---- 卡片 4：遮罩通道格式 ----
            var maskModeCard = CreateCard(T("遮罩通道格式", "マスクチャンネル形式", "Mask Channel Format", "마스크 채널 형식"));
            var maskSeg = new VisualElement();
            maskSeg.AddToClassList("sps-seg-group");
            _maskSingleBtn = new Button(() => ApplyEnumToAll("maskChannelMode", (int)SpsTugMaskChannelMode.SingleChannelAutoDerive))
            {
                text = T("黑白灰度", "グレースケール", "Grayscale", "흑백 그레이스케일")
            };
            _maskSingleBtn.AddToClassList("sps-seg-btn");
            _maskRgbaBtn = new Button(() => ApplyEnumToAll("maskChannelMode", (int)SpsTugMaskChannelMode.FourChannelRGBA))
            {
                text = T("RGBA 四通道", "RGBA 4ch", "RGBA 4-Channel", "RGBA 4채널")
            };
            _maskRgbaBtn.AddToClassList("sps-seg-btn");
            maskSeg.Add(_maskSingleBtn);
            maskSeg.Add(_maskRgbaBtn);
            maskModeCard.Add(maskSeg);

            _maskModeDesc = new Label();
            _maskModeDesc.AddToClassList("sps-hint-badge");
            maskModeCard.Add(_maskModeDesc);
            page.Add(maskModeCard);

            return page;
        }

        private void RunClearShaderCache()
        {
            var deleted = SpsTugShaderLibrary.ClearAllShaderCaches();
            var msg = deleted
                ? T("已清理 GPU 细分着色器缓存目录（下次构建时将自动按需重新生成）。",
                    "GPU 細分化シェーダーキャッシュを削除しました（次回ビルド時に自動再生成されます）。",
                    "Cleared GPU tessellation shader cache (it will regenerate automatically on the next build).",
                    "GPU 세분화 셰이더 캐시를 삭제했습니다 (다음 빌드 시 자동으로 다시 생성됩니다).")
                : T("当前没有需要清理的着色器缓存目录。",
                    "削除対象のシェーダーキャッシュはありません。",
                    "No shader cache folder found to clear.",
                    "삭제할 셰이더 캐시 폴더가 없습니다.");
            EditorUtility.DisplayDialog("SPS Socket Tug", msg, "OK");
        }
    }
}
