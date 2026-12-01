using System;
using UnityEngine;

namespace Vrc.SpsSocketTug.Editor.Core
{
    /// <summary>
    /// 遮罩解码结果：同时供 CPU（形态键烘焙 / 权重剥离 / 遮罩预览）与 GPU（着色器贴图）使用。
    /// 所有数值均为「作者绘制值」（不含 sRGB 伽马转换），保证 C# 与 HLSL 采样结果一致。
    /// </summary>
    internal sealed class SpsTugMask
    {
        public readonly int Width;
        public readonly int Height;
        public readonly float[] Pull;
        public readonly float[] Pinch;
        public readonly float[] Tess;
        public readonly float[] Stiffness;

        private Texture2D _linearTexture;

        /// <summary>
        /// 供着色器采样的线性 RGBA32 副本（首次访问时生成并缓存）。
        /// 路径 B 完全不需要纹理，因此这里做成懒加载，避免白白占显存。
        /// </summary>
        public Texture2D LinearTexture
        {
            get
            {
                if (_linearTexture == null) BuildLinearTexture();
                return _linearTexture;
            }
        }

        private SpsTugMask(int width, int height)
        {
            Width = width;
            Height = height;
            var count = width * height;
            Pull = new float[count];
            Pinch = new float[count];
            Tess = new float[count];
            Stiffness = new float[count];
        }

        /// <summary>
        /// 从任意 Unity 贴图（无论是否开启 Read/Write、何种压缩格式）读取像素并按通道模式解码。
        /// 使用 Graphics.Blit 到临时 RenderTexture 后 ReadPixels，绝不直接调用 tex.GetPixels()。
        /// </summary>
        public static SpsTugMask Load(Texture2D source, SpsTugMaskChannelMode mode)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));

            var w = Mathf.Max(1, source.width);
            var h = Mathf.Max(1, source.height);

            RenderTexture rt = null;
            RenderTexture previous = RenderTexture.active;
            Texture2D readable = null;
            try
            {
                rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                Graphics.Blit(source, rt);
                RenderTexture.active = rt;
                readable = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
                readable.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                readable.Apply(false, false);
            }
            finally
            {
                RenderTexture.active = previous;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
            }

            var mask = new SpsTugMask(w, h);
            var pixels = readable.GetPixels();
            UnityEngine.Object.DestroyImmediate(readable);

            var srgbSource = source.isDataSRGB;
            for (var i = 0; i < pixels.Length; i++)
            {
                var c = pixels[i];
                if (srgbSource)
                {
                    // Blit 已经把 sRGB 贴图线性化；这里再转回作者绘制值，
                    // 保证「在 PS 里画 0.5 灰」在任何导入设置下都得到 0.5 的语义。
                    c.r = LinearToSrgb(c.r);
                    c.g = LinearToSrgb(c.g);
                    c.b = LinearToSrgb(c.b);
                }

                if (mode == SpsTugMaskChannelMode.SingleChannelAutoDerive)
                {
                    var gray = Mathf.Clamp01(c.r);
                    mask.Pull[i] = gray;
                    mask.Pinch[i] = SmoothStep(0.72f, 0.98f, gray);
                    mask.Tess[i] = SmoothStep(0.005f, 0.25f, gray);
                    mask.Stiffness[i] = 0.5f;
                }
                else
                {
                    mask.Pull[i] = Mathf.Clamp01(c.r);
                    mask.Pinch[i] = Mathf.Clamp01(c.g);
                    mask.Tess[i] = Mathf.Clamp01(c.b);
                    mask.Stiffness[i] = Mathf.Clamp01(c.a);
                }
            }

            // 纹理按需生成（路径 B 不需要）
            return mask;
        }

        /// <summary>生成供 GPU 使用的线性 RGBA32 贴图副本（与 C# 解码结果完全一致）。</summary>
        private void BuildLinearTexture()
        {
            var tex = new Texture2D(Width, Height, TextureFormat.RGBA32, false, true)
            {
                name = "SpsTug_MaskLinear",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                anisoLevel = 0
            };

            var colors = new Color[Width * Height];
            for (var i = 0; i < colors.Length; i++)
            {
                colors[i] = new Color(Pull[i], Pinch[i], Tess[i], Stiffness[i]);
            }

            tex.SetPixels(colors);
            tex.Apply(false, false);
            _linearTexture = tex;
        }

        /// <summary>是否存在真正会产生位移的权重（R 牵引 / G 唇缘）。只有 B 通道不会产生任何变形。</summary>
        public bool HasPullArea
        {
            get
            {
                for (var i = 0; i < Pull.Length; i++)
                {
                    if (Pull[i] > 0.001f || Pinch[i] > 0.001f) return true;
                }

                return false;
            }
        }

        public float SamplePull(float u, float v) => SampleChannel(Pull, u, v);
        public float SamplePinch(float u, float v) => SampleChannel(Pinch, u, v);
        public float SampleTess(float u, float v) => SampleChannel(Tess, u, v);

        /// <summary>「只细分过渡带」的权重：4·m·(1-m)，在 m=0 与 m=1 处为 0、在 0.5 处最大。</summary>
        public static float BandWeight(float maskValue)
        {
            var m = Mathf.Clamp01(maskValue);
            return 4f * m * (1f - m);
        }

        /// <summary>采样「过渡带细分权重」：完全变形的内部（m=1）与完全不变的外部（m=0）都不需要细分。</summary>
        public float SampleTessBand(float u, float v) => BandWeight(SampleChannel(Tess, u, v));
        public float SampleStiffness(float u, float v) => SampleChannel(Stiffness, u, v);

        private float SampleChannel(float[] channel, float u, float v)
        {
            var x = Mathf.Clamp01(u) * (Width - 1);
            var y = Mathf.Clamp01(v) * (Height - 1);
            var x0 = Mathf.FloorToInt(x);
            var y0 = Mathf.FloorToInt(y);
            var x1 = Mathf.Min(x0 + 1, Width - 1);
            var y1 = Mathf.Min(y0 + 1, Height - 1);
            var fx = x - x0;
            var fy = y - y0;

            var c00 = channel[y0 * Width + x0];
            var c10 = channel[y0 * Width + x1];
            var c01 = channel[y1 * Width + x0];
            var c11 = channel[y1 * Width + x1];

            return Mathf.Lerp(Mathf.Lerp(c00, c10, fx), Mathf.Lerp(c01, c11, fx), fy);
        }

        /// <summary>
        /// 遮罩是否存在有效（非零）区域。
        /// 注意：变形只看 R（牵引）/ G（唇缘），而 B（细分）只是缓冲带；
        /// 因此任一通道有值都应视为「有效」，否则只画了 R/G 的手绘遮罩会被误判为全黑。
        /// </summary>
        public bool HasActiveArea
        {
            get
            {
                for (var i = 0; i < Tess.Length; i++)
                {
                    if (Tess[i] > 0.001f || Pull[i] > 0.001f || Pinch[i] > 0.001f) return true;
                }

                return false;
            }
        }

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            var t = Mathf.Clamp01((x - edge0) / Mathf.Max(1e-6f, edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        private static float LinearToSrgb(float value)
        {
            if (value <= 0f) return 0f;
            if (value >= 1f) return 1f;
            return value <= 0.0031308f
                ? value * 12.92f
                : 1.055f * Mathf.Pow(value, 1f / 2.4f) - 0.055f;
        }
    }
}
