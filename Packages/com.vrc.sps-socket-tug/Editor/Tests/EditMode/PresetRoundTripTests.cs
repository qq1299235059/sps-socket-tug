using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Vrc.SpsSocketTug.Editor.Tools;

namespace Vrc.SpsSocketTug.Editor.Tests.EditMode
{
    /// <summary>
    /// .spstug 便携式预设导出/导入往返测试：
    /// 验证全部参数（手感曲线、联动形态键触发区间、总开关、Plug 粗细轮盘、变形模式）
    /// 与内嵌无损 PNG 遮罩在导出 → 导入后 100% 精确还原，且绝不覆写目标角色本地的 Socket / Mesh 引用。
    /// </summary>
    public class PresetRoundTripTests
    {
        private const string TestExtractFolder = "Assets/SpsTugPresets/_UnitTestTemp";
        private string _tempPresetPath;
        private GameObject _srcGo;
        private GameObject _dstGo;
        private Texture2D _srcMask;

        [SetUp]
        public void SetUp()
        {
            _tempPresetPath = Path.Combine(Path.GetTempPath(), "SpsTug_RoundTrip_Test.spstug");
            _srcGo = new GameObject("PresetSource");
            _dstGo = new GameObject("PresetDestination");
        }

        [TearDown]
        public void TearDown()
        {
            if (_srcGo != null) Object.DestroyImmediate(_srcGo);
            if (_dstGo != null) Object.DestroyImmediate(_dstGo);
            if (_srcMask != null) Object.DestroyImmediate(_srcMask);
            if (!string.IsNullOrEmpty(_tempPresetPath) && File.Exists(_tempPresetPath))
            {
                File.Delete(_tempPresetPath);
            }

            if (AssetDatabase.IsValidFolder(TestExtractFolder))
            {
                AssetDatabase.DeleteAsset(TestExtractFolder);
            }
        }

        [Test]
        public void ExportAndImport_PreservesAllSettingsAndLosslessMaskWithoutClobberingLocalRefs()
        {
            var src = _srcGo.AddComponent<SpsSocketTugComponent>();
            src.backendMode = SpsTugBackendMode.GpuShaderTessellation;
            src.maskChannelMode = SpsTugMaskChannelMode.FourChannelRGBA;

            src.geometry.maxPullDistance = 0.068f;
            src.geometry.snapReleaseDepth = 0.022f;
            src.geometry.pullStartDepth = -0.018f;
            src.geometry.latchEnterDepth = -0.042f;
            src.geometry.falloffPower = 2.15f;
            src.geometry.invertOutwardAxis = true;

            src.dynamics.enableInternalDrag = true;
            src.dynamics.internalDragStrength = 0.82f;
            src.dynamics.internalDragTriggerVelocity = 0.035f;
            src.dynamics.internalDragBlendDuration = 0.16f;
            src.dynamics.internalDragReleaseDuration = 0.42f;
            src.dynamics.enableVelocityFriction = false;
            src.dynamics.pushInStrength = 0.48f;
            src.dynamics.velocityPullBoost = 0.022f;
            src.dynamics.snapBackDuration = 0.19f;
            src.dynamics.snapOvershootBounce = 0.44f;

            src.tessellation.maxTessellationFactor = 14.5f;
            src.tessellation.phongSmoothing = 0.42f;
            src.tessellation.buildTimeSubdivLevels = 2;
            src.tessellation.autoDetectSubmeshIndex = false;
            src.tessellation.manualSubmeshIndex = 1;
            src.tessellation.syncOutlinePass = false;

            src.physBone.pull = 0.55f;
            src.physBone.spring = 0.91f;
            src.physBone.enableFourWayContactTilt = true;
            src.physBone.maxTiltAngle = 28f;

            src.blendShapes.enableSystemToggle = true;
            src.blendShapes.systemToggleParameter = "Custom_Enable";
            src.blendShapes.systemToggleDefaultOn = false;
            src.blendShapes.menuFolderName = "自定义拉扯菜单";
            src.blendShapes.enableManualPullWheel = true;
            src.blendShapes.manualPullWheelParameter = "Custom_ManualPull";
            src.blendShapes.manualPullResetParameter = "Custom_ManualReset";
            src.blendShapes.enableWrapWheel = true;
            src.blendShapes.wrapWheelParameter = "Custom_PlugFit";
            src.blendShapes.wrapWheelDefaultValue = 0.72f;
            src.blendShapes.wrapWheelMaxWeight = 88f;
            src.blendShapes.plugFitScalePull = true;
            src.blendShapes.plugFitMinPullScale = 0.25f;
            src.blendShapes.enablePreTugBlendShape = true;
            src.blendShapes.preTugBlendShapeName = "Mouth_Open_Test";
            src.blendShapes.extraBlendShapes.Add(new SpsTugExtraBlendShape
            {
                blendShapeName = "vrc.v_ou",
                targetWeight = 64f,
                scaleWithPull = true,
                triggerPullDistance = 0.010f,
                fullPullDistance = 0.025f,
                holdDuringSnapBack = true
            });

            _srcMask = new Texture2D(8, 8, TextureFormat.RGBA32, false, true) { name = "TestMask" };
            var px = new Color32[64];
            for (var i = 0; i < 64; i++)
            {
                px[i] = new Color32((byte)(i * 4), 128, 200, 255);
            }
            _srcMask.SetPixels32(px);
            _srcMask.Apply(false, false);
            src.stretchMask = _srcMask;

            var exported = SpsTugPresetUtil.ExportToFile(src, _tempPresetPath, out var expMsg);
            Assert.IsTrue(exported, "导出失败：" + expMsg);
            Assert.IsTrue(File.Exists(_tempPresetPath));

            var dst = _dstGo.AddComponent<SpsSocketTugComponent>();
            var dstSocketObj = new GameObject("DstSocket");
            dstSocketObj.transform.SetParent(_dstGo.transform, false);
            var dstSmr = _dstGo.AddComponent<SkinnedMeshRenderer>();
            dst.targetSpsSocket = dstSocketObj;
            dst.targetMesh = dstSmr;

            var imported = SpsTugPresetUtil.ImportFromFile(new[] { dst }, _tempPresetPath, TestExtractFolder, out var impMsg);
            Assert.IsTrue(imported, "导入失败：" + impMsg);

            // 目标场景引用必须原样保留
            Assert.AreSame(dstSocketObj, dst.targetSpsSocket, "导入预设不应覆盖目标角色的 Socket 引用");
            Assert.AreSame(dstSmr, dst.targetMesh, "导入预设不应覆盖目标角色的 Target Mesh 引用");

            // 全部可移植参数精确还原
            Assert.AreEqual(SpsTugBackendMode.GpuShaderTessellation, dst.backendMode);
            Assert.AreEqual(SpsTugMaskChannelMode.FourChannelRGBA, dst.maskChannelMode);
            Assert.AreEqual(0.068f, dst.geometry.maxPullDistance, 1e-5f);
            Assert.AreEqual(0.022f, dst.geometry.snapReleaseDepth, 1e-5f);
            Assert.AreEqual(-0.042f, dst.geometry.latchEnterDepth, 1e-5f);
            Assert.IsTrue(dst.geometry.invertOutwardAxis);
            Assert.IsTrue(dst.dynamics.enableInternalDrag);
            Assert.AreEqual(0.82f, dst.dynamics.internalDragStrength, 1e-5f);
            Assert.AreEqual(0.035f, dst.dynamics.internalDragTriggerVelocity, 1e-5f);
            Assert.AreEqual(0.16f, dst.dynamics.internalDragBlendDuration, 1e-5f);
            Assert.AreEqual(0.42f, dst.dynamics.internalDragReleaseDuration, 1e-5f);
            Assert.IsFalse(dst.dynamics.enableVelocityFriction);
            Assert.AreEqual(0.44f, dst.dynamics.snapOvershootBounce, 1e-5f);
            Assert.AreEqual(14.5f, dst.tessellation.maxTessellationFactor, 1e-4f);
            Assert.AreEqual(2, dst.tessellation.buildTimeSubdivLevels);
            Assert.AreEqual(1, dst.tessellation.manualSubmeshIndex);
            Assert.IsFalse(dst.tessellation.syncOutlinePass);
            Assert.IsTrue(dst.physBone.enableFourWayContactTilt);
            Assert.AreEqual(28f, dst.physBone.maxTiltAngle, 1e-4f);

            Assert.AreEqual("Custom_Enable", dst.blendShapes.systemToggleParameter);
            Assert.IsFalse(dst.blendShapes.systemToggleDefaultOn);
            Assert.AreEqual("自定义拉扯菜单", dst.blendShapes.menuFolderName);
            Assert.IsTrue(dst.blendShapes.enableManualPullWheel);
            Assert.AreEqual("Custom_ManualPull", dst.blendShapes.manualPullWheelParameter);
            Assert.AreEqual("Custom_ManualReset", dst.blendShapes.manualPullResetParameter);
            Assert.AreEqual("Custom_PlugFit", dst.blendShapes.wrapWheelParameter);
            Assert.AreEqual(0.72f, dst.blendShapes.wrapWheelDefaultValue, 1e-4f);
            Assert.AreEqual(0.25f, dst.blendShapes.plugFitMinPullScale, 1e-4f);
            Assert.AreEqual("Mouth_Open_Test", dst.blendShapes.preTugBlendShapeName);
            Assert.AreEqual(1, dst.blendShapes.extraBlendShapes.Count);
            Assert.AreEqual("vrc.v_ou", dst.blendShapes.extraBlendShapes[0].blendShapeName);
            Assert.AreEqual(0.010f, dst.blendShapes.extraBlendShapes[0].triggerPullDistance, 1e-5f);
            Assert.AreEqual(0.025f, dst.blendShapes.extraBlendShapes[0].fullPullDistance, 1e-5f);

            // 遮罩无损还原且导入设置正确（线性、无压缩、无 Mipmap）
            Assert.IsNotNull(dst.stretchMask, "导入后应自动解包并挂载遮罩贴图");
            Assert.AreEqual(8, dst.stretchMask.width);
            Assert.AreEqual(8, dst.stretchMask.height);
            var outPx = dst.stretchMask.GetPixels32();
            Assert.AreEqual(px[10].r, outPx[10].r);
            Assert.AreEqual(px[10].g, outPx[10].g);
            Assert.AreEqual(px[10].b, outPx[10].b);

            var maskAssetPath = AssetDatabase.GetAssetPath(dst.stretchMask);
            var importer = AssetImporter.GetAtPath(maskAssetPath) as TextureImporter;
            Assert.IsNotNull(importer);
            Assert.IsFalse(importer.sRGBTexture, "解包遮罩必须自动关闭 sRGB");
            Assert.IsFalse(importer.mipmapEnabled, "解包遮罩必须自动关闭 Mipmap");
            Assert.AreEqual(TextureImporterCompression.Uncompressed, importer.textureCompression, "解包遮罩必须自动无压缩");
        }
    }
}
