using nadena.dev.ndmf;
using Vrc.SpsSocketTug.Editor.Plugin;

[assembly: ExportsPlugin(typeof(SpsSocketTugPlugin))]

namespace Vrc.SpsSocketTug.Editor.Plugin
{
    /// <summary>
    /// NDMF 插件入口：把 SPS Socket Tug 接进 VRChat Avatar 的非破坏性构建生命周期。
    /// </summary>
    internal sealed class SpsSocketTugPlugin : Plugin<SpsSocketTugPlugin>
    {
        public override string QualifiedName => "com.vrc.sps-socket-tug";

        public override string DisplayName => "SPS Socket Tug";

        protected override void Configure()
        {
            // 阶段一：校验 + 生成 FX 控制器 + VRCFury FullController 参数注入桥接。
            // 放在 Modular Avatar 之前，保证 Socket 即使位于尚未展开的 MA 预制件里也能被正确引用。
            InPhase(BuildPhase.Generating)
                .BeforePlugin("nadena.dev.modular-avatar")
                .Run("SPS Socket Tug: 校验并生成 VRCFury 参数桥接", SpsTugPipeline.Generating);

            // 阶段二：网格 / 材质 / 骨骼改动 + 填充动画曲线。
            // 放在 Modular Avatar 之后，确保骨骼索引、合并后的网格与材质数组处于最终稳定态。
            InPhase(BuildPhase.Transforming)
                .AfterPlugin("nadena.dev.modular-avatar")
                .Run("SPS Socket Tug: 应用网格与变形资产", SpsTugPipeline.Transforming);

            // 阶段三：兜底清理 IEditorOnly 组件，保证上传白名单安全。
            InPhase(BuildPhase.Optimizing)
                .Run("SPS Socket Tug: 清理配置组件", SpsTugPipeline.Cleanup);
        }
    }
}
