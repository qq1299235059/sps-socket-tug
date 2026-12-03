using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.UI
{
    /// <summary>
    /// 可视化图解 1：拔出生命周期深度轴（Painter2D）。
    /// 直观展示：插入锁存 → 预包裹触发 → 开始牵引 → 粘连拉伸区 → 崩开回弹点。
    /// </summary>
    internal sealed class PullLifecycleDiagram : VisualElement
    {
        private float _latchDepth = -0.030f;
        private float _pullStart = -0.015f;
        private float _releaseDepth = 0.045f;
        private bool _wrapEnabled;
        private float _wrapLeadDepth = -0.020f;
        private float _previewStretch = 0.65f;

        public PullLifecycleDiagram()
        {
            AddToClassList("sps-lifecycle-canvas");
            generateVisualContent += OnGenerate;
        }

        public void UpdateValues(float latch, float start, float releaseDepth, bool wrapEnabled, float wrapLead, float previewStretch)
        {
            _latchDepth = latch;
            _pullStart = start;
            _releaseDepth = Mathf.Max(start + 0.004f, releaseDepth);
            _wrapEnabled = wrapEnabled;
            _wrapLeadDepth = wrapLead;
            _previewStretch = Mathf.Clamp01(previewStretch);
            MarkDirtyRepaint();
        }

        private void OnGenerate(MeshGenerationContext ctx)
        {
            var w = contentRect.width;
            var h = contentRect.height;
            if (w < 40f || h < 20f) return;

            var p = ctx.painter2D;
            var isDark = EditorGUIUtility.isProSkin;

            const float minMm = -0.10f;
            const float maxMm = 0.12f;
            float padX = 12f;
            float trackW = w - padX * 2f;
            float trackY = h * 0.52f;
            float trackH = 10f;

            float MapX(float val)
            {
                var t = Mathf.InverseLerp(minMm, maxMm, Mathf.Clamp(val, minMm, maxMm));
                return padX + t * trackW;
            }

            // 1. 背景轨道
            p.fillColor = isDark ? new Color(0.16f, 0.18f, 0.22f, 1f) : new Color(0.78f, 0.80f, 0.84f, 1f);
            p.BeginPath();
            TraceRect(p, padX, trackY - trackH * 0.5f, trackW, trackH);
            p.Fill();

            // 2. 深插锁存区（最左到 latchDepth）
            var xLatch = MapX(_latchDepth);
            var xZero = MapX(0f);
            var xStart = MapX(_pullStart);
            var xRelease = MapX(_releaseDepth);

            p.fillColor = new Color(0.20f, 0.72f, 0.96f, 0.32f);
            p.BeginPath();
            TraceRect(p, padX, trackY - trackH * 0.5f, Mathf.Max(2f, xLatch - padX), trackH);
            p.Fill();

            // 3. 粘连拉伸区（pullStart 到 releaseDepth）
            if (xRelease > xStart)
            {
                p.fillColor = new Color(1.0f, 0.52f, 0.22f, 0.62f);
                p.BeginPath();
                TraceRect(p, xStart, trackY - trackH * 0.5f, xRelease - xStart, trackH);
                p.Fill();
            }

            // 4. 0mm 洞口基准线
            p.strokeColor = isDark ? new Color(1f, 1f, 1f, 0.35f) : new Color(0.2f, 0.2f, 0.25f, 0.4f);
            p.lineWidth = 1f;
            p.BeginPath();
            p.MoveTo(new Vector2(xZero, trackY - 14f));
            p.LineTo(new Vector2(xZero, trackY + 14f));
            p.Stroke();

            // 5. 关键节点标记
            DrawMarker(p, xLatch, trackY, new Color(0.26f, 0.82f, 1f, 1f), 5f);
            if (_wrapEnabled)
            {
                var xWrap = MapX(_wrapLeadDepth);
                DrawDiamond(p, xWrap, trackY - 11f, new Color(0.75f, 0.48f, 1f, 1f), 4.5f);
            }
            DrawMarker(p, xStart, trackY, new Color(1f, 0.78f, 0.24f, 1f), 5f);

            // 6. 当前预览拉伸点
            var previewDepth = Mathf.Lerp(_pullStart, _releaseDepth, _previewStretch);
            var xPrev = MapX(previewDepth);
            p.fillColor = new Color(1f, 0.94f, 0.45f, 1f);
            p.strokeColor = new Color(0.1f, 0.1f, 0.12f, 0.9f);
            p.lineWidth = 1.5f;
            p.BeginPath();
            p.Arc(new Vector2(xPrev, trackY), 4.5f, Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
            p.Fill();
            p.Stroke();
        }

        private static void DrawMarker(Painter2D p, float x, float y, Color col, float r)
        {
            p.strokeColor = col;
            p.lineWidth = 2f;
            p.BeginPath();
            p.MoveTo(new Vector2(x, y - 10f));
            p.LineTo(new Vector2(x, y + 10f));
            p.Stroke();

            p.fillColor = col;
            p.BeginPath();
            p.Arc(new Vector2(x, y + 11f), r * 0.6f, Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
            p.Fill();
        }

        private static void DrawDiamond(Painter2D p, float x, float y, Color col, float r)
        {
            p.fillColor = col;
            p.BeginPath();
            p.MoveTo(new Vector2(x, y - r));
            p.LineTo(new Vector2(x + r, y));
            p.LineTo(new Vector2(x, y + r));
            p.LineTo(new Vector2(x - r, y));
            p.ClosePath();
            p.Fill();
        }

        private static void TraceRect(Painter2D p, float x, float y, float w, float h)
        {
            p.MoveTo(new Vector2(x, y));
            p.LineTo(new Vector2(x + w, y));
            p.LineTo(new Vector2(x + w, y + h));
            p.LineTo(new Vector2(x, y + h));
            p.ClosePath();
        }
    }

    /// <summary>
    /// 可视化图解 2：左右双曲线图（Painter2D）。
    /// 左侧：漏斗纵切面曲线（实时响应 FalloffPower 与 RimPinchStrength）；
    /// 右侧：崩开回弹阻尼震荡波形（实时响应 SnapBackDuration 与 SnapOvershootBounce）。
    /// </summary>
    internal sealed class CurveAndBounceDiagram : VisualElement
    {
        private float _falloffPower = 1.65f;
        private float _rimPinch = 0.85f;
        private float _snapDuration = 0.12f;
        private float _snapOvershoot = 0.35f;

        public CurveAndBounceDiagram()
        {
            AddToClassList("sps-curves-canvas");
            generateVisualContent += OnGenerate;
        }

        public void UpdateValues(float falloffPower, float rimPinch, float snapDuration, float snapOvershoot)
        {
            _falloffPower = falloffPower;
            _rimPinch = rimPinch;
            _snapDuration = snapDuration;
            _snapOvershoot = snapOvershoot;
            MarkDirtyRepaint();
        }

        private void OnGenerate(MeshGenerationContext ctx)
        {
            var w = contentRect.width;
            var h = contentRect.height;
            if (w < 80f || h < 40f) return;

            var p = ctx.painter2D;
            var isDark = EditorGUIUtility.isProSkin;
            var gridCol = isDark ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.09f);
            var axisCol = isDark ? new Color(1f, 1f, 1f, 0.22f) : new Color(0f, 0f, 0f, 0.25f);

            var gap = 14f;
            var halfW = (w - gap) * 0.5f;
            var padTop = 8f;
            var padBottom = 10f;
            var plotH = h - padTop - padBottom;

            // ========== 左侧：漏斗纵切面曲线 ==========
            DrawPanelGrid(p, 0f, padTop, halfW, plotH, gridCol, axisCol, 0.82f);

            // 对称漏斗轮廓（从左边缘到中心再到右边缘）
            var baseY = padTop + plotH * 0.82f;
            var peakH = plotH * 0.72f;
            var steps = 40;

            // 填充区域
            p.fillColor = new Color(1.0f, 0.55f, 0.22f, 0.22f);
            p.BeginPath();
            p.MoveTo(new Vector2(2f, baseY));
            for (var i = 0; i <= steps; i++)
            {
                var u = (float)i / steps; // 0..1
                var radial = Mathf.Abs(u - 0.5f) * 2f; // 0=中心, 1=外缘
                var pullMask = 1f - radial;
                var smooth = pullMask * pullMask * (3f - 2f * pullMask);
                var height = Mathf.Pow(smooth, Mathf.Max(0.1f, _falloffPower));

                // 唇缘收束向中心聚拢的视觉示意
                var pinchPull = Mathf.Lerp(1f, 0.62f, _rimPinch * smooth * 0.75f);
                var x = halfW * 0.5f + (u - 0.5f) * (halfW - 4f) * pinchPull;
                var y = baseY - height * peakH;
                p.LineTo(new Vector2(x, y));
            }
            p.LineTo(new Vector2(halfW - 2f, baseY));
            p.ClosePath();
            p.Fill();

            // 曲线描边
            p.strokeColor = new Color(1.0f, 0.66f, 0.28f, 0.95f);
            p.lineWidth = 2f;
            p.lineJoin = LineJoin.Round;
            p.BeginPath();
            for (var i = 0; i <= steps; i++)
            {
                var u = (float)i / steps;
                var radial = Mathf.Abs(u - 0.5f) * 2f;
                var pullMask = 1f - radial;
                var smooth = pullMask * pullMask * (3f - 2f * pullMask);
                var height = Mathf.Pow(smooth, Mathf.Max(0.1f, _falloffPower));
                var pinchPull = Mathf.Lerp(1f, 0.62f, _rimPinch * smooth * 0.75f);
                var x = halfW * 0.5f + (u - 0.5f) * (halfW - 4f) * pinchPull;
                var y = baseY - height * peakH;
                if (i == 0) p.MoveTo(new Vector2(x, y));
                else p.LineTo(new Vector2(x, y));
            }
            p.Stroke();

            // ========== 右侧：回弹阻尼波形 ==========
            var rx = halfW + gap;
            var zeroFrac = 0.68f;
            DrawPanelGrid(p, rx, padTop, halfW, plotH, gridCol, axisCol, zeroFrac);

            var zeroY = padTop + plotH * zeroFrac;
            var ampUp = plotH * 0.58f;
            var ampDown = plotH * 0.28f;
            // 把 snapDuration (0.03..0.40s) 映射到可见波形占比，直观体现快慢
            var durRatio = Mathf.Lerp(0.38f, 0.95f, Mathf.InverseLerp(0.03f, 0.40f, _snapDuration));
            var overshoot = Mathf.Clamp01(_snapOvershoot);

            var curve = new AnimationCurve(
                new Keyframe(0f, 1f),
                new Keyframe(0.45f, -overshoot * 0.55f),
                new Keyframe(0.75f, overshoot * 0.20f),
                new Keyframe(1f, 0f));

            p.strokeColor = new Color(0.32f, 0.85f, 1f, 0.95f);
            p.lineWidth = 2f;
            p.BeginPath();
            var bSteps = 40;
            for (var i = 0; i <= bSteps; i++)
            {
                var t = (float)i / bSteps;
                var x = rx + 2f + t * (halfW - 4f);
                var sampleT = durRatio > 1e-4f ? t / durRatio : 1f;
                var val = sampleT <= 1f ? curve.Evaluate(sampleT) : 0f;
                var y = val >= 0f ? zeroY - val * ampUp : zeroY - val * ampDown;
                if (i == 0) p.MoveTo(new Vector2(x, y));
                else p.LineTo(new Vector2(x, y));
            }
            p.Stroke();
        }

        private static void DrawPanelGrid(Painter2D p, float x, float y, float w, float h, Color gridCol, Color axisCol, float zeroFrac)
        {
            p.strokeColor = gridCol;
            p.lineWidth = 1f;
            p.BeginPath();
            p.MoveTo(new Vector2(x, y + h * 0.25f)); p.LineTo(new Vector2(x + w, y + h * 0.25f));
            p.MoveTo(new Vector2(x, y + h * 0.5f)); p.LineTo(new Vector2(x + w, y + h * 0.5f));
            p.MoveTo(new Vector2(x + w * 0.5f, y)); p.LineTo(new Vector2(x + w * 0.5f, y + h));
            p.Stroke();

            var zy = y + h * zeroFrac;
            p.strokeColor = axisCol;
            p.BeginPath();
            p.MoveTo(new Vector2(x, zy));
            p.LineTo(new Vector2(x + w, zy));
            p.Stroke();
        }
    }

    /// <summary>
    /// 遮罩贴图通道预览器：支持查看 RGBA 综合 / R 牵引 / G 收口 / B 细分单通道。
    /// 使用纯内存小尺寸缩略图并在卸载时自动销毁，零显存泄漏。
    /// </summary>
    internal sealed class MaskChannelPreviewElement : VisualElement
    {
        internal enum ChannelView
        {
            All,
            RedPull,
            GreenPinch,
            BlueTess
        }

        private readonly Image _image;
        private readonly Label _emptyLabel;
        private Texture2D _previewTex;
        private Texture2D _lastSource;
        private ChannelView _lastChannel = ChannelView.All;
        private SpsTugMaskChannelMode _lastMode = SpsTugMaskChannelMode.SingleChannelAutoDerive;

        public MaskChannelPreviewElement(bool large = false)
        {
            AddToClassList(large ? "sps-mask-thumb-lg" : "sps-mask-thumb-wrap");

            _image = new Image { scaleMode = ScaleMode.ScaleToFit };
            _image.AddToClassList("sps-mask-thumb-img");
            _image.AddToClassList("sps-hidden");

            _emptyLabel = new Label(SpsTugL10n.T("未设置\n遮罩", "マスク\n未設定", "No\nMask", "마스크\n미지정"));
            _emptyLabel.AddToClassList("sps-mask-empty");

            Add(_image);
            Add(_emptyLabel);

            RegisterCallback<DetachFromPanelEvent>(_ => DisposeTexture());
        }

        public void SetMask(Texture2D source, SpsTugMaskChannelMode mode, ChannelView channel = ChannelView.All, bool forceRefresh = false)
        {
            if (!forceRefresh && source == _lastSource && channel == _lastChannel && mode == _lastMode && (_previewTex != null || source == null))
            {
                return;
            }

            _lastSource = source;
            _lastChannel = channel;
            _lastMode = mode;

            if (source == null)
            {
                DisposeTexture();
                _image.AddToClassList("sps-hidden");
                _emptyLabel.RemoveFromClassList("sps-hidden");
                return;
            }

            RebuildPreviewTexture(source, mode, channel);
            _emptyLabel.AddToClassList("sps-hidden");
            _image.RemoveFromClassList("sps-hidden");
        }

        private void RebuildPreviewTexture(Texture2D source, SpsTugMaskChannelMode mode, ChannelView channel)
        {
            DisposeTexture();

            const int size = 128;
            RenderTexture rt = null;
            var prev = RenderTexture.active;
            Texture2D raw = null;
            try
            {
                rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                Graphics.Blit(source, rt);
                RenderTexture.active = rt;
                raw = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
                raw.ReadPixels(new Rect(0, 0, size, size), 0, 0, false);
                raw.Apply(false, false);

                var srcPixels = raw.GetPixels();
                var outPixels = new Color[srcPixels.Length];
                var srgb = source.isDataSRGB;

                for (var i = 0; i < srcPixels.Length; i++)
                {
                    var c = srcPixels[i];
                    if (srgb)
                    {
                        c.r = Mathf.LinearToGammaSpace(Mathf.Clamp01(c.r));
                        c.g = Mathf.LinearToGammaSpace(Mathf.Clamp01(c.g));
                        c.b = Mathf.LinearToGammaSpace(Mathf.Clamp01(c.b));
                    }

                    float pull, pinch, tess;
                    if (mode == SpsTugMaskChannelMode.SingleChannelAutoDerive)
                    {
                        var gray = Mathf.Clamp01(c.r);
                        pull = gray;
                        pinch = SmoothStep(0.72f, 0.98f, gray);
                        tess = SmoothStep(0.005f, 0.25f, gray);
                    }
                    else
                    {
                        pull = Mathf.Clamp01(c.r);
                        pinch = Mathf.Clamp01(c.g);
                        tess = Mathf.Clamp01(c.b);
                    }

                    switch (channel)
                    {
                        case ChannelView.RedPull:
                            outPixels[i] = new Color(pull, pull * 0.25f, pull * 0.2f, 1f);
                            break;
                        case ChannelView.GreenPinch:
                            outPixels[i] = new Color(pinch * 0.2f, pinch, pinch * 0.45f, 1f);
                            break;
                        case ChannelView.BlueTess:
                            outPixels[i] = new Color(tess * 0.28f, tess * 0.65f, tess, 1f);
                            break;
                        default:
                            outPixels[i] = new Color(pull, pinch, tess, 1f);
                            break;
                    }
                }

                _previewTex = new Texture2D(size, size, TextureFormat.RGBA32, false, false)
                {
                    hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                _previewTex.SetPixels(outPixels);
                _previewTex.Apply(false, false);
                _image.image = _previewTex;
            }
            catch (Exception)
            {
                _image.image = source;
            }
            finally
            {
                RenderTexture.active = prev;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (raw != null) UnityEngine.Object.DestroyImmediate(raw);
            }
        }

        private static float SmoothStep(float e0, float e1, float x)
        {
            var t = Mathf.Clamp01((x - e0) / Mathf.Max(1e-6f, e1 - e0));
            return t * t * (3f - 2f * t);
        }

        public void DisposeTexture()
        {
            if (_previewTex != null)
            {
                UnityEngine.Object.DestroyImmediate(_previewTex);
                _previewTex = null;
            }
            _image.image = null;
        }
    }

    /// <summary>UI Toolkit 通用构建助手（统一加载样式表、统一语言字体与创建滑杆/切换组）。</summary>
    internal static class SpsTugUIBind
    {
        private const string StylesheetPath = "Packages/com.vrc.sps-socket-tug/Editor/UI/Styles/SpsTugEditor.uss";
        private static readonly Font[] CachedLanguageFonts = new Font[4];

        internal static void ApplyTheme(VisualElement root)
        {
            var uss = AssetDatabase.LoadAssetAtPath<StyleSheet>(StylesheetPath);
            if (uss != null && !root.styleSheets.Contains(uss))
            {
                root.styleSheets.Add(uss);
            }

            if (!EditorGUIUtility.isProSkin)
            {
                root.AddToClassList("sps-light");
            }

            ApplyLanguageFont(root);
        }

        /// <summary>
        /// 为整棵 UI 树绑定与当前语言一致的单一系统字体，避免 Windows 下 Unity UI Toolkit
        /// 在简体中文/日文/韩文间混用 Yu Gothic 与微软雅黑导致同一行内部分字加粗、部分字变细。
        /// </summary>
        internal static void ApplyLanguageFont(VisualElement root)
        {
            if (root == null) return;
            try
            {
                var idx = Mathf.Clamp((int)SpsTugL10n.Current, 0, 3);
                if (CachedLanguageFonts[idx] == null)
                {
                    string[] candidates;
                    switch (SpsTugL10n.Current)
                    {
                        case SpsTugLanguage.Ja:
                            candidates = new[] { "Yu Gothic UI", "Meiryo UI", "Hiragino Kaku Gothic ProN", "Noto Sans CJK JP", "Segoe UI" };
                            break;
                        case SpsTugLanguage.Ko:
                            candidates = new[] { "Malgun Gothic", "Apple SD Gothic Neo", "Noto Sans CJK KR", "Segoe UI" };
                            break;
                        case SpsTugLanguage.En:
                            candidates = new[] { "Segoe UI", "Microsoft YaHei UI", "Helvetica Neue", "Arial" };
                            break;
                        default:
                            candidates = new[] { "Microsoft YaHei UI", "Microsoft YaHei", "PingFang SC", "Noto Sans CJK SC", "Segoe UI" };
                            break;
                    }

                    CachedLanguageFonts[idx] = Font.CreateDynamicFontFromOSFont(candidates, 12);
                }

                if (CachedLanguageFonts[idx] != null)
                {
                    root.style.unityFontDefinition = FontDefinition.FromFont(CachedLanguageFonts[idx]);
                }
            }
            catch (Exception)
            {
                // 无图形环境或系统字体不可用时静默回退默认字体
            }
        }

        internal static VisualElement CreateLabeledSlider(
            string label,
            string tooltip,
            float min,
            float max,
            Func<float, string> formatValue,
            out Slider slider,
            out Label valueLabel)
        {
            var box = new VisualElement();
            box.AddToClassList("sps-slider-row");
            box.tooltip = tooltip;

            var header = new VisualElement();
            header.AddToClassList("sps-slider-header");

            var lbl = new Label(label);
            lbl.AddToClassList("sps-slider-label");

            valueLabel = new Label(formatValue(min));
            valueLabel.AddToClassList("sps-slider-value");

            header.Add(lbl);
            header.Add(valueLabel);

            slider = new Slider(min, max);
            slider.AddToClassList("sps-slider-control");

            box.Add(header);
            box.Add(slider);
            return box;
        }

        internal static VisualElement CreateLegendDot(Color color, string text)
        {
            var item = new VisualElement();
            item.AddToClassList("sps-legend-item");

            var dot = new VisualElement();
            dot.AddToClassList("sps-legend-dot");
            dot.style.backgroundColor = new StyleColor(color);

            var lbl = new Label(text);
            lbl.AddToClassList("sps-legend-text");

            item.Add(dot);
            item.Add(lbl);
            return item;
        }
    }
}
