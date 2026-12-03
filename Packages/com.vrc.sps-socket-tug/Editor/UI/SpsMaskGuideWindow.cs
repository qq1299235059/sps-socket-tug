using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Vrc.SpsSocketTug;

namespace Vrc.SpsSocketTug.Editor.UI
{
    /// <summary>
    /// 遮罩绘制规范窗口（UI Toolkit，支持中/日/英/韩四语言）：
    /// 提供清晰的黑白灰度 / RGBA 四通道绘制规范、柔边羽化示意与 Unity 导入设置检查。
    /// </summary>
    public sealed class SpsMaskGuideWindow : EditorWindow
    {
        private SpsSocketTugComponent _component;

        internal static void OpenFor(SpsSocketTugComponent component)
        {
            var title = SpsTugL10n.T("遮罩绘制规范", "マスク描画ガイド", "Mask Painting Guide", "마스크 제작 가이드");
            var window = GetWindow<SpsMaskGuideWindow>(false, title, true);
            window.titleContent = new GUIContent(title);
            window.minSize = new Vector2(400f, 520f);
            window._component = component != null ? component : SpsTugUiUtil.FindComponentInSelection();
            window.Rebuild();
            window.Show();
            window.Focus();
        }

        private void OnEnable()
        {
            if (_component == null) _component = SpsTugUiUtil.FindComponentInSelection();
            SpsTugL10n.LanguageChanged += OnLanguageChanged;
        }

        private void OnDisable()
        {
            SpsTugL10n.LanguageChanged -= OnLanguageChanged;
        }

        private void OnLanguageChanged()
        {
            titleContent = new GUIContent(SpsTugL10n.T("遮罩绘制规范", "マスク描画ガイド", "Mask Painting Guide", "마스크 제작 가이드"));
            Rebuild();
        }

        public void CreateGUI()
        {
            Rebuild();
        }

        private void Rebuild()
        {
            if (rootVisualElement == null) return;
            var root = rootVisualElement;
            root.Clear();
            root.AddToClassList("sps-window-root");
            SpsTugUIBind.ApplyTheme(root);

            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.style.flexGrow = 1;
            root.Add(scroll);

            // ---- 顶部标题 ----
            var hero = new VisualElement();
            hero.AddToClassList("sps-hero");
            var top = new VisualElement();
            top.AddToClassList("sps-hero-top");
            var tg = new VisualElement();
            tg.AddToClassList("sps-hero-title-group");
            var title = new Label(SpsTugL10n.T("遮罩绘制规范", "マスク描画ガイド", "Mask Painting Guide", "마스크 제작 가이드"));
            title.AddToClassList("sps-hero-title");
            var pill = new Label("UV0 Mask");
            pill.AddToClassList("sps-version-pill");
            tg.Add(title);
            tg.Add(pill);
            top.Add(tg);

            var sub = new Label(SpsTugL10n.T(
                "在 PS / Substance Painter / Blender 中沿角色主贴图 UV0 直接绘制，手绘过渡更贴合模型结构。",
                "PS / Substance Painter / Blender でメインテクスチャの UV0 に沿って直接ペイントすると、モデル形状に綺麗に馴染みます。",
                "Paint directly along the character's main UV0 in Photoshop, Substance Painter, or Blender for the cleanest topology fit.",
                "PS / Substance Painter / Blender에서 메인 텍스처의 UV0에 맞춰 직접 그리면 모델 구조에 자연스럽게 맞습니다."));
            sub.AddToClassList("sps-hero-sub");
            hero.Add(top);
            hero.Add(sub);
            scroll.Add(hero);

            // ---- 卡片 1：黑白灰度图（推荐） ----
            var grayCard = CreateCard(SpsTugL10n.T(
                "方式一：黑白灰度图（推荐，最简单）",
                "方法1：グレースケール（推奨・最も簡単）",
                "Method 1: Grayscale Mask (Recommended)",
                "방식 1: 흑백 그레이스케일 (권장 · 가장 간편)"));
            grayCard.Add(new MaskGradientBar());

            grayCard.Add(CreateColorRow(new Color(0.08f, 0.08f, 0.09f),
                SpsTugL10n.T("纯黑 (0%)", "純黒 (0%)", "Black (0%)", "순검정 (0%)"),
                SpsTugL10n.T("完全静止不动，周围无关区域务必保持纯黑", "完全に動かさない領域。周辺は必ず純黒にしてください", "Completely static. Keep all unaffected skin pure black.", "완전 고정 영역. 주변 무관 부위는 반드시 순검정으로 유지하세요.")));
            grayCard.Add(CreateColorRow(new Color(0.55f, 0.55f, 0.58f),
                SpsTugL10n.T("柔和灰 (1~99%)", "グレー (1~99%)", "Gray (1–99%)", "부드러운 회색 (1~99%)"),
                SpsTugL10n.T("平滑羽化过渡区，决定拉出弧度与自动细分范围", "滑らかなフェザー移行帯。引き伸びの曲線と自動細分化範囲が決まります", "Smooth feathered falloff controlling stretch curve and auto-subdivision.", "부드러운 페더링 전환 구간. 당김 곡선과 자동 세분화 범위를 결정합니다.")));
            grayCard.Add(CreateColorRow(new Color(0.96f, 0.96f, 0.98f),
                SpsTugL10n.T("纯白 (100%)", "純白 (100%)", "White (100%)", "순백색 (100%)"),
                SpsTugL10n.T("入口核心区域，按最大拉长距离完整跟随", "入口の中心領域。最大引き伸ばし距離まで100%追従します", "Core socket rim moving 100% of the Max Pull Distance.", "입구 핵심 영역. 최대 당김 거리까지 100% 따라옵니다.")));

            var grayTip = new Label(SpsTugL10n.T(
                "使用灰度图时，请在「变形模式 → 遮罩通道格式」中选择「黑白灰度」。",
                "グレースケール使用時は「変形モード → マスクチャンネル形式」で「グレースケール」を選択してください。",
                "When using a grayscale mask, select Grayscale under Deform Mode → Mask Channel Format.",
                "흑백 마스크 사용 시 '변형 모드 → 마스크 채널 형식'에서 '흑백 그레이스케일'을 선택하세요."));
            grayTip.AddToClassList("sps-hint-badge");
            grayCard.Add(grayTip);
            scroll.Add(grayCard);

            // ---- 卡片 2：RGBA 四通道（进阶） ----
            var rgbaCard = CreateCard(SpsTugL10n.T(
                "方式二：RGBA 四通道（进阶精细控制）",
                "方法2：RGBA 4チャンネル（上級者向け）",
                "Method 2: RGBA 4-Channel (Advanced)",
                "방식 2: RGBA 4채널 (고급 정밀 제어)"));
            rgbaCard.Add(CreateColorRow(new Color(0.95f, 0.30f, 0.32f),
                SpsTugL10n.T("R 红通道", "R チャンネル", "R Channel", "R 레드 채널"),
                SpsTugL10n.T("拉扯权重（必绘）：0 = 不动，1 = 100% 跟随拉长", "引っ張りウェイト（必須）：0 = 固定、1 = 100%追従", "Pull weight (required): 0 = static, 1 = 100% stretch.", "당김 가중치 (필수): 0 = 고정, 1 = 100% 당겨짐.")));
            rgbaCard.Add(CreateColorRow(new Color(0.28f, 0.84f, 0.48f),
                SpsTugL10n.T("G 绿通道", "G チャンネル", "G Channel", "G 그린 채널"),
                SpsTugL10n.T("预留辅助通道：常规直接填黑（0）即可", "予備チャンネル：通常は黒（0）のままでOKです", "Reserved helper channel: leave black (0) normally.", "예비 보조 채널: 일반적으로 검정(0)으로 두면 됩니다.")));
            rgbaCard.Add(CreateColorRow(new Color(0.30f, 0.62f, 0.98f),
                SpsTugL10n.T("B 蓝通道", "B チャンネル", "B Channel", "B 블루 채널"),
                SpsTugL10n.T("细分区域：涂白表示重点加密三角面（留黑则按 R 自动推导）", "細分化マスク：白で高密度化（黒なら R から自動推定）", "Subdivision mask: paint white where extra density is needed.", "세분화 영역: 흰색으로 칠한 곳을 집중 분할합니다.")));
            rgbaCard.Add(CreateColorRow(new Color(0.76f, 0.78f, 0.84f),
                SpsTugL10n.T("A Alpha", "A アルファ", "A Alpha", "A 알파"),
                SpsTugL10n.T("局部柔软度：1 = 正常拉伸，越低越硬（常规填白即可）", "柔らかさ：1 = 標準、低いほど硬め（通常は白）", "Local softness: 1 = normal, lower = stiffer (leave white normally).", "국소 부드러움: 1 = 기본, 낮을수록 단단함 (일반적으로 흰색).")));
            scroll.Add(rgbaCard);

            // ---- 卡片 3：绘制与导入注意事项 ----
            var specCard = CreateCard(SpsTugL10n.T(
                "绘制与 Unity 导入要求",
                "描画および Unity インポート要件",
                "Painting & Unity Import Settings",
                "제작 및 Unity 임포트 요구사항"));
            specCard.Add(CreateBullet(
                SpsTugL10n.T("UV 对应", "UV 対応", "UV Match", "UV 일치"),
                SpsTugL10n.T("必须与目标网格的 UV0（主贴图 UV）完全一致。", "対象メッシュの UV0（メイン UV）と完全に一致させてください。", "Must match the target mesh's UV0 (primary texture UV).", "대상 메시의 UV0(메인 텍스처 UV)와 완전히 일치해야 합니다.")));
            specCard.Add(CreateBullet(
                SpsTugL10n.T("画布尺寸", "解像度", "Resolution", "해상도"),
                SpsTugL10n.T("建议 512×512 或 1024×1024 PNG，无需 4K。", "512×512 または 1024×1024 の PNG 推奨（4K不要）。", "512×512 or 1024×1024 PNG is ideal; 4K is unnecessary.", "512×512 또는 1024×1024 PNG 권장 (4K 불필요).")));
            specCard.Add(CreateBullet(
                SpsTugL10n.T("笔刷羽化", "ブラシ境界", "Feathering", "페더링"),
                SpsTugL10n.T("务必使用柔边笔刷做平滑渐变，避免硬边导致拉扯折痕；UV 接缝处向外多涂 4~8px 防接缝。", "ソフトブラシで滑らかにぼかし、UVシーム外側に4〜8px余白を塗ってください。", "Use a soft brush to avoid hard creases; pad UV seams by 4–8 px.", "부드러운 브러시로 그라데이션을 주고 UV 심 바깥으로 4~8px 여유를 칠하세요.")));
            specCard.Add(CreateBullet(
                SpsTugL10n.T("导入设置", "Import設定", "Import", "임포트 설정"),
                SpsTugL10n.T("在 Unity 中关闭 sRGB (Color Texture)、关闭 Generate Mip Maps、Compression 设为 None。", "Unity 側で sRGB をオフ、Generate Mip Maps をオフ、Compression を None に設定。", "Disable sRGB (Color Texture), disable Generate Mip Maps, set Compression to None.", "Unity에서 sRGB 끄기, Generate Mip Maps 끄기, Compression을 None으로 설정하세요.")));

            if (_component != null && _component.stretchMask != null)
            {
                var actionRow = new VisualElement();
                actionRow.AddToClassList("sps-row");
                actionRow.style.marginTop = 8;

                var fixBtn = new Button(() =>
                {
                    if (SpsTugUiUtil.TryOptimizeMaskImport(_component.stretchMask, out var msg))
                    {
                        Debug.Log("[SPS Socket Tug] " + msg);
                        EditorUtility.DisplayDialog(
                            SpsTugL10n.T("遮罩导入设置", "マスクインポート設定", "Mask Import Settings", "마스크 임포트 설정"),
                            msg,
                            SpsTugL10n.T("好", "OK", "OK", "확인"));
                    }
                })
                {
                    text = SpsTugL10n.T("一键优化当前遮罩导入设置", "現在のマスク設定を自動最適化", "Auto-Optimize Current Mask Import", "현재 마스크 임포트 설정 자동 최적화")
                };
                fixBtn.AddToClassList("sps-btn-primary");
                fixBtn.style.flexGrow = 1;

                var pingBtn = new Button(() => SpsTugUiUtil.SelectObject(_component.stretchMask))
                {
                    text = SpsTugL10n.T("定位遮罩", "選択", "Ping", "위치 찾기")
                };
                pingBtn.AddToClassList("sps-btn");

                actionRow.Add(fixBtn);
                actionRow.Add(pingBtn);
                specCard.Add(actionRow);
            }

            scroll.Add(specCard);
        }

        private static VisualElement CreateCard(string title)
        {
            var card = new VisualElement();
            card.AddToClassList("sps-card");
            var t = new Label(title);
            t.AddToClassList("sps-card-title");
            card.Add(t);
            return card;
        }

        private static VisualElement CreateColorRow(Color swatch, string name, string desc)
        {
            var row = new VisualElement();
            row.AddToClassList("sps-row");
            row.style.marginBottom = 6;
            row.style.alignItems = Align.FlexStart;

            var dot = new VisualElement();
            dot.style.width = 12;
            dot.style.height = 12;
            dot.style.borderTopLeftRadius = 3;
            dot.style.borderTopRightRadius = 3;
            dot.style.borderBottomLeftRadius = 3;
            dot.style.borderBottomRightRadius = 3;
            dot.style.borderTopWidth = 1;
            dot.style.borderBottomWidth = 1;
            dot.style.borderLeftWidth = 1;
            dot.style.borderRightWidth = 1;
            dot.style.borderTopColor = new Color(1f, 1f, 1f, 0.25f);
            dot.style.borderBottomColor = new Color(1f, 1f, 1f, 0.25f);
            dot.style.borderLeftColor = new Color(1f, 1f, 1f, 0.25f);
            dot.style.borderRightColor = new Color(1f, 1f, 1f, 0.25f);
            dot.style.backgroundColor = swatch;
            dot.style.marginRight = 8;
            dot.style.marginTop = 2;
            dot.style.flexShrink = 0;

            var nameLbl = new Label(name);
            nameLbl.AddToClassList("sps-slot-label");
            nameLbl.style.width = 96;
            nameLbl.style.flexShrink = 0;

            var descLbl = new Label(desc);
            descLbl.AddToClassList("sps-card-subtitle");
            descLbl.style.fontSize = 11;
            descLbl.style.flexGrow = 1;
            descLbl.style.flexShrink = 1;

            row.Add(dot);
            row.Add(nameLbl);
            row.Add(descLbl);
            return row;
        }

        private static VisualElement CreateBullet(string key, string text)
        {
            var row = new VisualElement();
            row.AddToClassList("sps-row");
            row.style.marginBottom = 6;
            row.style.alignItems = Align.FlexStart;

            var k = new Label("• " + key);
            k.AddToClassList("sps-slot-label");
            k.style.width = 84;
            k.style.flexShrink = 0;

            var v = new Label(text);
            v.AddToClassList("sps-card-subtitle");
            v.style.fontSize = 11;
            v.style.flexGrow = 1;
            v.style.flexShrink = 1;

            row.Add(k);
            row.Add(v);
            return row;
        }

        /// <summary>绘制从纯黑 → 羽化灰 → 纯白的直观渐变示意条。</summary>
        private sealed class MaskGradientBar : VisualElement
        {
            public MaskGradientBar()
            {
                style.height = 24;
                style.marginBottom = 10;
                style.borderTopLeftRadius = 5;
                style.borderTopRightRadius = 5;
                style.borderBottomLeftRadius = 5;
                style.borderBottomRightRadius = 5;
                style.overflow = Overflow.Hidden;
                style.borderTopWidth = 1;
                style.borderBottomWidth = 1;
                style.borderLeftWidth = 1;
                style.borderRightWidth = 1;
                style.borderTopColor = new Color(0.32f, 0.36f, 0.44f);
                style.borderBottomColor = new Color(0.32f, 0.36f, 0.44f);
                style.borderLeftColor = new Color(0.32f, 0.36f, 0.44f);
                style.borderRightColor = new Color(0.32f, 0.36f, 0.44f);
                generateVisualContent += OnGenerate;
            }

            private void OnGenerate(MeshGenerationContext ctx)
            {
                var w = contentRect.width;
                var h = contentRect.height;
                if (w < 10f || h < 4f) return;

                var p = ctx.painter2D;
                const int steps = 48;
                var segW = w / steps;
                for (var i = 0; i < steps; i++)
                {
                    var t = i / (float)(steps - 1);
                    var smooth = t * t * (3f - 2f * t);
                    p.fillColor = new Color(smooth, smooth, smooth, 1f);
                    p.BeginPath();
                    p.MoveTo(new Vector2(i * segW, 0f));
                    p.LineTo(new Vector2((i + 1) * segW + 0.5f, 0f));
                    p.LineTo(new Vector2((i + 1) * segW + 0.5f, h));
                    p.LineTo(new Vector2(i * segW, h));
                    p.ClosePath();
                    p.Fill();
                }
            }
        }
    }
}
