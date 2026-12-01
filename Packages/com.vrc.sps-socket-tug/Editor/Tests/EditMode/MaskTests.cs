using NUnit.Framework;
using UnityEngine;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.Tests.EditMode
{
    public class MaskTests
    {
        private Texture2D _texture;

        [TearDown]
        public void TearDown()
        {
            if (_texture != null) Object.DestroyImmediate(_texture);
        }

        [Test]
        public void FourChannelMask_DecodesEachChannelExactly()
        {
            _texture = CreateTexture(4, 4, (x, y) => new Color(0.25f, 0.5f, 0.75f, 1f));
            var mask = SpsTugMask.Load(_texture, SpsTugMaskChannelMode.FourChannelRGBA);

            Assert.AreEqual(4, mask.Width);
            Assert.AreEqual(4, mask.Height);
            Assert.AreEqual(0.25f, mask.SamplePull(0.5f, 0.5f), 0.01f);
            Assert.AreEqual(0.5f, mask.SamplePinch(0.5f, 0.5f), 0.01f);
            Assert.AreEqual(0.75f, mask.SampleTess(0.5f, 0.5f), 0.01f);
            Assert.AreEqual(1.0f, mask.SampleStiffness(0.5f, 0.5f), 0.01f);
        }

        [Test]
        public void SingleChannelMask_AutoDerivesPinchAndTess()
        {
            // 8x8：左半黑、右半白。双线性采样在 0.1 / 0.9 处分别落在纯黑/纯白像素内部。
            _texture = CreateTexture(8, 8, (x, y) => x < 4 ? Color.black : new Color(1f, 1f, 1f, 1f));
            var mask = SpsTugMask.Load(_texture, SpsTugMaskChannelMode.SingleChannelAutoDerive);

            Assert.AreEqual(0f, mask.SamplePull(0.1f, 0.5f), 0.02f, "黑色区域不应有牵引权重");
            Assert.AreEqual(1f, mask.SamplePull(0.9f, 0.5f), 0.02f, "白色区域应有满额牵引权重");
            Assert.AreEqual(0f, mask.SamplePinch(0.1f, 0.5f), 0.02f, "黑色区域不应有唇缘收束");
            Assert.AreEqual(1f, mask.SamplePinch(0.9f, 0.5f), 0.02f, "纯白区域应有唇缘收束");
            Assert.Greater(mask.SampleTess(0.9f, 0.5f), 0.5f, "白色区域应激活细分缓冲带");
            Assert.IsTrue(mask.HasPullArea);
            Assert.IsTrue(mask.HasActiveArea);
        }

        [Test]
        public void LinearTexture_MatchesDecodedChannels()
        {
            _texture = CreateTexture(2, 2, (x, y) => new Color(0.1f * (x + 1), 0.2f * (y + 1), 0.3f, 0.5f));
            var mask = SpsTugMask.Load(_texture, SpsTugMaskChannelMode.FourChannelRGBA);

            Assert.IsNotNull(mask.LinearTexture);
            Assert.AreEqual(mask.SampleTess(0.5f, 0.5f), mask.LinearTexture.GetPixel(0, 0).b, 0.01f);
        }

        [Test]
        public void HasActiveArea_FalseForAllBlackMask()
        {
            _texture = CreateTexture(4, 4, (x, y) => Color.black);
            var mask = SpsTugMask.Load(_texture, SpsTugMaskChannelMode.SingleChannelAutoDerive);
            Assert.IsFalse(mask.HasActiveArea);
        }

        private static Texture2D CreateTexture(int width, int height, System.Func<int, int, Color> pixel)
        {
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false, true);
            var pixels = new Color[width * height];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    pixels[y * width + x] = pixel(x, y);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(false, false);
            return tex;
        }
    }
}
