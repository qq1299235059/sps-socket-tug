using NUnit.Framework;
using Vrc.SpsSocketTug.Editor.Tests;

namespace Vrc.SpsSocketTug.Editor.Tests.EditMode
{
    /// <summary>
    /// 端到端管线测试：在内存中搭一个最小 Avatar，真实跑一遍 NDMF 的 AvatarProcessor，
    /// 断言 IEditorOnly 组件被销毁、形态键与动画、VRCFury 参数桥接全部生成。
    /// </summary>
    public class PipelineTests
    {
        [Test]
        public void SyntheticAvatar_BuildsDeformationAssets()
        {
#if SPS_TUG_HAS_VRCFURY
            var ok = SpsTugSmokeTest.Run(out var report);
            Assert.IsTrue(ok, "SPS Socket Tug 集成自检失败：\n" + report);
            StringAssert.Contains("RESULT: PASS", report);
#else
            Assert.Ignore("Skipped: VRCFury (com.vrcfury.vrcfury) is not installed.");
#endif
        }
    }
}
