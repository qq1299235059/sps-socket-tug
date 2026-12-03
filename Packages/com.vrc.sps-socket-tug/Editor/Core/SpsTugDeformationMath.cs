using UnityEngine;

namespace Vrc.SpsSocketTug.Editor.Core
{
    /// <summary>与 <c>SpsSocketTugCore.hlsl</c> 严格同构的 CPU 变形求值器。任何公式改动必须两边同步。</summary>
    internal struct SpsTugEvalParams
    {
        public float PullLatch;
        public float Depth;
        public float PlugRadius;
        public float SignedVelocity;
        public float MaxPullDist;
        public float StartPullDepth;
        public float ReleaseDepth;
        public float FalloffPower;
        public float PinchStrength;
        public float VelPullFactor;
        public float PushInStrength;
        public float RefPlugRadius;
        public float ScaleByRadius;
        public Vector3 SocketLocalOrigin;
        public Vector3 SocketLocalAxis;
    }

    internal static class SpsTugDeformationMath
    {
        public static Vector3 Evaluate(
            Vector3 basePos,
            float pull,
            float pinch,
            float stiffness,
            SpsTugEvalParams p)
        {
            if (pull <= 1e-5f && pinch <= 1e-5f) return basePos;
            if (Mathf.Abs(p.PullLatch) + Mathf.Abs(p.SignedVelocity) <= 1e-5f) return basePos;

            var axis = p.SocketLocalAxis.sqrMagnitude > 1e-12f ? p.SocketLocalAxis.normalized : Vector3.forward;

            var radiusScale = Mathf.Lerp(1f, Mathf.Clamp01(p.PlugRadius / Mathf.Max(1e-4f, p.RefPlugRadius)), Mathf.Clamp01(p.ScaleByRadius));

            var pullSpan = Mathf.Max(1e-4f, p.ReleaseDepth - p.StartPullDepth);
            var pullFrac = Mathf.Clamp01((p.Depth - p.StartPullDepth) / pullSpan);
            var pullDepthLocal = pullFrac * p.MaxPullDist;
            var velTermLocal = p.SignedVelocity >= 0f
                ? p.SignedVelocity * p.VelPullFactor
                : p.SignedVelocity * p.VelPullFactor * p.PushInStrength;

            var signedDisp = (pullDepthLocal * p.PullLatch + velTermLocal) * radiusScale;
            signedDisp = Mathf.Clamp(signedDisp, -p.MaxPullDist * 0.45f, p.MaxPullDist * 1.25f);

            var exponent = p.FalloffPower * Mathf.Lerp(0.65f, 2.2f, Mathf.Clamp01(stiffness));
            var axialWeight = Mathf.Pow(SmoothStep01(pull), Mathf.Max(0.01f, exponent));
            var axialOffset = axis * (signedDisp * axialWeight);

            var rel = basePos - p.SocketLocalOrigin;
            var along = Vector3.Dot(rel, axis);
            var radial = rel - axis * along;
            var r0 = radial.magnitude + 1e-5f;

            var outwardFrac = Mathf.Clamp01(signedDisp / Mathf.Max(1e-5f, p.MaxPullDist));
            var pinchAlpha = Mathf.Clamp01(p.PullLatch) * Mathf.Clamp01(pinch) * p.PinchStrength * outwardFrac;
            var targetR = Mathf.Max(0.001f, p.PlugRadius);
            var newR = Mathf.Lerp(r0, targetR, pinchAlpha);
            var radialOffset = radial / r0 * (newR - r0);

            return basePos + axialOffset + radialOffset;
        }

        /// <summary>构建一组标准求值参数（用于构建期烘焙：latch 固定为 1，速度项为 0）。</summary>
        public static SpsTugEvalParams BuildBakeParams(
            SpsTugInstance inst,
            float depth,
            float latch,
            float plugRadius)
        {
            var geo = inst.Geometry;
            return new SpsTugEvalParams
            {
                PullLatch = latch,
                Depth = depth,
                PlugRadius = plugRadius,
                SignedVelocity = 0f,
                MaxPullDist = geo.maxPullDistance,
                StartPullDepth = geo.pullStartDepth,
                ReleaseDepth = geo.GetEffectiveReleaseDepth(),
                FalloffPower = geo.falloffPower,
                PinchStrength = geo.rimPinchStrength,
                VelPullFactor = inst.Dynamics.velocityPullBoost,
                PushInStrength = inst.Dynamics.pushInStrength,
                RefPlugRadius = geo.referencePlugRadius,
                ScaleByRadius = geo.scaleByPlugRadius ? 1f : 0f,
                SocketLocalOrigin = inst.Socket.OriginLocal,
                SocketLocalAxis = inst.Socket.OutwardAxisLocal
            };
        }

        private static float SmoothStep01(float x)
        {
            x = Mathf.Clamp01(x);
            return x * x * (3f - 2f * x);
        }
    }
}
