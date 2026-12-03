using NUnit.Framework;
using UnityEngine;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.Tests.EditMode
{
    /// <summary>
    /// CPU 变形数学的核心行为测试（与 HLSL 同构的公式）：
    /// 未激活不动、遮罩外不动、拔出时沿轴拉出、唇缘向 Plug 半径收束、位移有硬上限。
    /// </summary>
    public class DeformationMathTests
    {
        private const float MaxPull = 0.045f;

        private static SpsTugEvalParams Params(float latch, float depth, float plugRadius = 0.02f, float releaseDepth = MaxPull)
        {
            return new SpsTugEvalParams
            {
                PullLatch = latch,
                Depth = depth,
                PlugRadius = plugRadius,
                SignedVelocity = 0f,
                MaxPullDist = MaxPull,
                StartPullDepth = -0.015f,
                ReleaseDepth = releaseDepth,
                FalloffPower = 1.65f,
                PinchStrength = 0.85f,
                VelPullFactor = 0.015f,
                PushInStrength = 0.35f,
                RefPlugRadius = 0.025f,
                ScaleByRadius = 1f,
                SocketLocalOrigin = Vector3.zero,
                SocketLocalAxis = Vector3.forward
            };
        }

        [Test]
        public void NoLatch_MeansNoDeformation()
        {
            var vertex = new Vector3(0.01f, 0f, 0f);
            var result = SpsTugDeformationMath.Evaluate(vertex, 1f, 1f, 0.5f, Params(0f, MaxPull));
            Assert.AreEqual(vertex, result, "锁存为 0 时绝不能产生任何位移（防未插先吸）");
        }

        [Test]
        public void OutsideMask_MeansNoDeformation()
        {
            var vertex = new Vector3(0.04f, 0.04f, 0f);
            var result = SpsTugDeformationMath.Evaluate(vertex, 0f, 0f, 0.5f, Params(1f, MaxPull));
            Assert.AreEqual(vertex, result, "遮罩权重为 0 的顶点必须纹丝不动（边界零裂缝）");
        }

        [Test]
        public void PulledVertex_MovesAlongOutwardAxis()
        {
            var vertex = new Vector3(0.005f, 0f, 0f);
            var result = SpsTugDeformationMath.Evaluate(vertex, 1f, 0f, 0.5f, Params(1f, MaxPull));

            var displacement = result - vertex;
            Assert.Greater(displacement.z, 1e-4f, "应该沿 +Z（外法线）拉出");
            Assert.Less(Mathf.Abs(displacement.x), 1e-4f, "无唇缘收束时不应有轴向以外的偏移");
        }

        [Test]
        public void DeeperDepth_PullsFurther()
        {
            var vertex = new Vector3(0.005f, 0f, 0f);
            var shallow = SpsTugDeformationMath.Evaluate(vertex, 1f, 0f, 0.5f, Params(1f, -0.005f));
            var deep = SpsTugDeformationMath.Evaluate(vertex, 1f, 0f, 0.5f, Params(1f, MaxPull));

            Assert.Greater(deep.z, shallow.z, "深度越靠外，拉出距离越大（单调性）");
        }

        [Test]
        public void Displacement_IsClampedToSafetyRange()
        {
            var vertex = new Vector3(0.002f, 0f, 0f);
            var extreme = SpsTugDeformationMath.Evaluate(vertex, 1f, 1f, 0f, Params(5f, 10f));
            Assert.LessOrEqual(Mathf.Abs(extreme.z - vertex.z), MaxPull * 1.25f + 1e-4f,
                "位移必须被硬上限钳制，避免极端参数把网格拉飞");
        }

        [Test]
        public void RimPinch_BringsRimTowardsPlugRadius()
        {
            // 唇缘顶点位于半径 0.03 处，Plug 半径 0.01
            var vertex = new Vector3(0.03f, 0f, 0f);
            var p = Params(1f, MaxPull, 0.01f);

            var withoutPinch = SpsTugDeformationMath.Evaluate(vertex, 1f, 0f, 0.5f, p);
            var withPinch = SpsTugDeformationMath.Evaluate(vertex, 1f, 1f, 0.5f, p);

            var rWithout = new Vector2(withoutPinch.x, withoutPinch.y).magnitude;
            var rWith = new Vector2(withPinch.x, withPinch.y).magnitude;

            Assert.Less(rWith, rWithout, "唇缘收束应当把半径收紧");
            Assert.Less(Mathf.Abs(rWith - 0.01f), Mathf.Abs(rWithout - 0.01f),
                "收束后的半径应更接近 Plug 实时半径");
        }

        [Test]
        public void PushInLatch_ProducesNegativeAxialOffset()
        {
            var vertex = new Vector3(0.005f, 0f, 0f);
            var result = SpsTugDeformationMath.Evaluate(vertex, 1f, 0f, 0.5f, Params(-0.45f, MaxPull));
            Assert.Less(result.z, vertex.z, "负锁存（回弹过冲）应把网格向体内推，形成果冻回震");
        }

        [Test]
        public void ScaleByPlugRadius_ReducesPullForThinPlugs()
        {
            var vertex = new Vector3(0.005f, 0f, 0f);
            var thin = Params(1f, MaxPull, 0.005f);
            var thick = Params(1f, MaxPull, 0.05f);

            var thinResult = SpsTugDeformationMath.Evaluate(vertex, 1f, 0f, 0.5f, thin);
            var thickResult = SpsTugDeformationMath.Evaluate(vertex, 1f, 0f, 0.5f, thick);

            Assert.Less(thinResult.z, thickResult.z, "细物体应触发更小幅度，避免过度外翻");
        }

        [Test]
        public void IndependentReleaseDepth_ReachesFullStretchExactlyAtReleaseDepth()
        {
            // 起拉 -15mm，极限位置调近到 +15mm，但最大拉长距离仍为 45mm
            var vertex = new Vector3(0.005f, 0f, 0f);
            var pAtRelease = Params(1f, 0.015f, 0.025f, releaseDepth: 0.015f);
            var pMid = Params(1f, 0.000f, 0.025f, releaseDepth: 0.015f);

            var rAtRelease = SpsTugDeformationMath.Evaluate(vertex, 1f, 0f, 0.5f, pAtRelease);
            var rMid = SpsTugDeformationMath.Evaluate(vertex, 1f, 0f, 0.5f, pMid);

            Assert.AreEqual(MaxPull, rAtRelease.z - vertex.z, 1e-4f, "到达独立脱钩极限深度时应恰好达到 100% MaxPullDist");
            Assert.AreEqual(MaxPull * 0.5f, rMid.z - vertex.z, 1e-4f, "起拉与极限正中点应恰好达到 50% MaxPullDist");
        }
    }
}
