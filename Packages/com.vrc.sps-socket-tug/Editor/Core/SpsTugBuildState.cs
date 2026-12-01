using System.Collections.Generic;
using UnityEngine;

namespace Vrc.SpsSocketTug.Editor.Core
{
    /// <summary>
    /// 存放在 NDMF BuildContext 中的跨阶段共享状态（Generating → Transforming → 清理）。
    /// </summary>
    internal sealed class SpsTugBuildState
    {
        public readonly List<SpsTugInstance> Instances = new List<SpsTugInstance>();

        /// <summary>本次构建共用的资源容器路径（由首个实例创建后复用）。</summary>
        public string AssetContainerPath;

        /// <summary>已经处理过的渲染器（用于多 Socket 作用于同一 Body 时的链式处理与统计）。</summary>
        public readonly Dictionary<SkinnedMeshRenderer, int> RendererSocketCount = new Dictionary<SkinnedMeshRenderer, int>();

        /// <summary>防止 NDMF 重复调度同一阶段（例如 Preview 与 Build 同时触发）。</summary>
        public bool GeneratingDone;
        public bool TransformingDone;

        public int NextIndex()
        {
            return Instances.Count;
        }
    }
}
