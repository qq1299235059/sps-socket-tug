using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Vrc.SpsSocketTug;

namespace Vrc.SpsSocketTug.Editor.UI
{
    /// <summary>
    /// 遮罩绘制规范窗口（UI Toolkit）：
    /// 提供清晰的黑白灰度 / RGBA 四通道绘制规范、柔边羽化示意与 Unity 导入设置检查。
    /// </summary>
    public sealed class SpsMaskGuideWindow : EditorWindow
    {
        private SpsSocketTugComponent _component;

        internal static void OpenFor(SpsSocketTugComponent component)
        {
            var window = GetWindow<SpsMaskGuideWindow>(false, "遮罩绘制规范", true);
            window.minSize = new Vector2(400f, 520f);
            window._component = component != null ? component : SpsTugUiUtil.FindComponentInSelection();
            window.Rebuild();
            window.Show();
            window.Focus();
        }

        private void OnEnable()
        {
            if (_component == null) _component = SpsTugUiUtil.FindComponentInSelection();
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
            var title = new Label("遮罩绘制规范");
            title.AddToClassList("sps-hero-title");
            var pill = new Label("UV0 Mask");
            pill.AddToClassList("sps-version-pill");
            tg.Add(title);
            tg.Add(pill);
            top.Add(tg);

            var sub = new Label("在 PS / Substance Painter / Blender 中沿角色主贴图 UV0 直接绘制，手绘过渡更贴合模型结构。");
            sub.AddToClassList("sps-hero-sub");
            hero.Add(top);
            hero.Add(sub);
            scroll.Add(hero);

            // ---- 卡片 1：黑白灰度图（推荐） ----
            var grayCard = CreateCard("方式一：黑白灰度图（推荐，最简单）");
            grayCard.Add(new MaskGradientBar());

            grayCard.Add(CreateColorRow(new Color(0.08f, 0.08f, 0.09f), "纯黑 (0%)", "完全静止不动，周围无关区域务必保持纯黑"));
            grayCard.Add(CreateColorRow(new Color(0.55f, 0.55f, 0.58f), "柔和灰 (1~99%)", "平滑羽化过渡区，决定拉出弧度与自动细分范围"));
            grayCard.Add(CreateColorRow(new Color(0.96f, 0.96f, 0.98f), "纯白 (100%)", "入口核心区域，按最大拉长距离完整跟随"));

            var grayTip = new Label("使用灰度图时，请在「变形模式 → 遮罩通道格式」中选择「黑白灰度」。");
            grayTip.AddToClassList("sps-hint-badge");
            grayCard.Add(grayTip);
            scroll.Add(grayCard);

            // ---- 卡片 2：RGBA 四通道（进阶） ----
            var rgbaCard = CreateCard("方式二：RGBA 四通道（进阶精细控制）");
            rgbaCard.Add(CreateColorRow(new Color(0.95f, 0.30f, 0.32f), "R 红通道", "拉扯权重（必绘）：0 = 不动，1 = 100% 跟随拉长"));
            rgbaCard.Add(CreateColorRow(new Color(0.28f, 0.84f, 0.48f), "G 绿通道", "预留辅助通道：常规直接填黑（0）即可"));
            rgbaCard.Add(CreateColorRow(new Color(0.30f, 0.62f, 0.98f), "B 蓝通道", "细分区域：涂白表示重点加密三角面（留黑则按 R 自动推导）"));
            rgbaCard.Add(CreateColorRow(new Color(0.76f, 0.78f, 0.84f), "A Alpha", "局部柔软度：1 = 正常拉伸，越低越硬（常规填白即可）"));
            scroll.Add(rgbaCard);

            // ---- 卡片 3：绘制与导入注意事项 ----
            var specCard = CreateCard("绘制与 Unity 导入要求");
            specCard.Add(CreateBullet("UV 对应", "必须与目标网格的 UV0（主贴图 UV）完全一致。"));
            specCard.Add(CreateBullet("画布尺寸", "建议 512×512 或 1024×1024 PNG，无需 4K。"));
            specCard.Add(CreateBullet("笔刷羽化", "务必使用柔边笔刷做平滑渐变，避免硬边导致拉扯折痕；UV 接缝处向外多涂 4~8px 防接缝。"));
            specCard.Add(CreateBullet("导入设置", "在 Unity 中关闭 sRGB (Color Texture)、关闭 Generate Mip Maps、Compression 设为 None。"));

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
                        EditorUtility.DisplayDialog("遮罩导入设置", msg, "好");
                    }
                }) { text = "一键优化当前遮罩导入设置" };
                fixBtn.AddToClassList("sps-btn-primary");
                fixBtn.style.flexGrow = 1;

                var pingBtn = new Button(() => SpsTugUiUtil.SelectObject(_component.stretchMask)) { text = "定位遮罩" };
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
            nameLbl.style.width = 92;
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
            k.style.width = 76;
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
                    // 模拟平滑羽化曲线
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
