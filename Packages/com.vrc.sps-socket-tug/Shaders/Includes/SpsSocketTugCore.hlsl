#ifndef SPS_SOCKET_TUG_CORE_INCLUDED
#define SPS_SOCKET_TUG_CORE_INCLUDED

// =============================================================================
// SpsSocketTugCore.hlsl
// 跨着色器框架（lilToon Custom Insert / Poiyomi Patched Pass / Standalone DX11）
// 统一复用的遮罩解码、防破面细分因子计算、非线性悬链线牵引、唇缘收口与法线重算核心库
// =============================================================================

struct SpsTugMaskWeights
{
    float pull;      // R: 轴向牵引权重 [0..1]
    float pinch;     // G: 唇缘径向收口权重 [0..1]
    float tess;      // B: 硬件细分激活遮罩 [0..1]
    float stiffness; // A: 局部组织刚度调制 [0..1]
};

struct SpsTugParams
{
    float  pullLatch;         // FX 驱动：状态锁存 [0..1]（可带负值回弹过冲，如 -0.1 ~ 1.0）
    float  depth;             // FX 驱动：SPS 注入深度（Local 单位）
    float  plugRadius;        // FX 驱动：SPS 注入半径（Local 单位）
    float  signedVel;         // FX 驱动：有符号运动速度
    float  maxPullDist;       // 最大粘连拉出距离（Local 单位）
    float  startPullDepth;    // 起始牵引深度阈值（Local 单位）
    float  releaseDepth;      // 脱钩弹回极限深度（Local 单位，达到此处即满拉）
    float  falloffPower;      // 基础衰减幂次
    float  pinchStrength;     // 唇缘收束强度 [0..1]
    float  velPullFactor;     // 速度牵引增益
    float  pushInStrength;    // 推入微陷强度
    float  refPlugRadius;     // 参考标准半径
    float  scaleByRadius;     // 0 或 1
    float  maskChannelMode;   // 0 = 单通道自动推导, 1 = 四通道 RGBA
    float  phongStrength;     // Phong 曲面圆润强度 [0..1]
    float  maxTessFactor;     // 最大硬件细分倍率
    float3 socketLocalOrigin; // 模型局部空间入口原点
    float3 socketLocalAxis;   // 模型局部空间外法线单位向量
};

// 1. 遮罩解码：同时兼容新手单通道灰度图（Mode 0）与进阶四通道 RGBA 图（Mode 1）
inline SpsTugMaskWeights SpsTugDecodeMask(float4 rawTexel, float maskChannelMode)
{
    SpsTugMaskWeights w;
    if (maskChannelMode < 0.5)
    {
        float gray = rawTexel.r;
        w.pull      = gray;
        // 单通道自动推导：仅在最靠近洞口的高亮圈（0.72 ~ 1.0）产生唇缘收束
        w.pinch     = smoothstep(0.72, 0.98, gray);
        // 单通道自动推导：将低阈值区放大作为细分缓冲带，保证变形边缘平滑过渡
        w.tess      = smoothstep(0.005, 0.25, gray);
        w.stiffness = 0.5;
    }
    else
    {
        w.pull      = rawTexel.r;
        w.pinch     = rawTexel.g;
        w.tess      = rawTexel.b;
        w.stiffness = rawTexel.a;
    }
    return w;
}

// 2. 防裂口（Anti-Cracking）对称边细分因子计算
// 严格要求：每条共享边仅依赖该边两个端点 (1,2), (2,0), (0,1) 的对称均值，保证相邻 Patch 逐位一致
inline void SpsTugCalcSymmetricTessFactors(
    float tessMask0, float tessMask1, float tessMask2,
    float activeSignal, float maxTessFactor,
    out float edge0, out float edge1, out float edge2, out float insideFactor)
{
    float gate = step(0.0005, abs(activeSignal));

    // 「只细分过渡带」：m=1（完全变形区，整体平移）与 m=0（完全不变区）都不需要加密，
    // 真正会露出多边形棱角的是 0<m<1 的衰减带，因此用 4m(1-m) 做带通。
    float b0 = 4.0 * tessMask0 * (1.0 - tessMask0);
    float b1 = 4.0 * tessMask1 * (1.0 - tessMask1);
    float b2 = 4.0 * tessMask2 * (1.0 - tessMask2);

    float m0 = 0.5 * (b1 + b2);
    float m1 = 0.5 * (b2 + b0);
    float m2 = 0.5 * (b0 + b1);

    edge0 = lerp(1.0, maxTessFactor, saturate(m0 * gate));
    edge1 = lerp(1.0, maxTessFactor, saturate(m1 * gate));
    edge2 = lerp(1.0, maxTessFactor, saturate(m2 * gate));
    insideFactor = (edge0 + edge1 + edge2) * 0.33333334;
}

// 3. Phong Tessellation 切平面投影辅助函数
inline float3 SpsTugProjectOntoPlane(float3 pt, float3 planeOrigin, float3 planeNormal)
{
    return pt - dot(pt - planeOrigin, planeNormal) * planeNormal;
}

// 4. 目标锚点求解器：默认采用高稳定模式 D2（局部矩阵 + 注入参数）；
// 若定义了宏 SPS_TUG_CUSTOM_RESOLVE_TARGET（模式 D1：扫描 _VFGridFinal），则自动交由外部三维扫描器接管
inline void SpsTugResolveTargetWS(
    float4x4 objToWorld,
    SpsTugParams p,
    out float3 sockOriginWS,
    out float3 pullAxisWS,
    out float  avatarScale,
    out float  targetRadiusWS)
{
    sockOriginWS = mul(objToWorld, float4(p.socketLocalOrigin, 1.0)).xyz;
    float3 scaledAxis = mul((float3x3)objToWorld, p.socketLocalAxis);
    avatarScale  = max(1e-4, length(scaledAxis));
    pullAxisWS   = scaledAxis / avatarScale;

#ifdef SPS_TUG_CUSTOM_RESOLVE_TARGET
    // 模式 D1 扩展钩子：从 _VFGridFinal 扫描最近激活 Plug 更新 pullAxisWS 与 targetRadiusWS
    SPS_TUG_CUSTOM_RESOLVE_TARGET(sockOriginWS, pullAxisWS, avatarScale, targetRadiusWS);
#else
    targetRadiusWS = max(0.001, p.plugRadius * avatarScale);
#endif
}

// 5b. 单点求值版本（供 lilToon 等「只有插值后的位置/UV、没有三角形三个角点」的注入点使用）
//     与 SpsTugEvaluatePointWS 的数学完全一致，只是省掉了 Phong 圆润项。
inline float3 SpsTugEvaluatePointSimpleWS(
    float3 posWS,
    float4 maskSample,
    float4x4 objToWorld,
    SpsTugParams p)
{
    SpsTugMaskWeights mw = SpsTugDecodeMask(maskSample, p.maskChannelMode);
    float3 basePosWS = posWS;

    float activeMag = abs(p.pullLatch) + abs(p.signedVel);
    if (activeMag <= 1e-5 || (mw.pull <= 1e-5 && mw.pinch <= 1e-5))
    {
        return basePosWS;
    }

    float3 sockOriginWS, pullAxisWS;
    float  avatarScale, targetRadiusWS;
    SpsTugResolveTargetWS(objToWorld, p, sockOriginWS, pullAxisWS, avatarScale, targetRadiusWS);

    float radiusScale = lerp(1.0, saturate(p.plugRadius / max(1e-4, p.refPlugRadius)), p.scaleByRadius);

    float pullSpan       = max(1e-4, p.releaseDepth - p.startPullDepth);
    float pullFrac       = saturate((p.depth - p.startPullDepth) / pullSpan);
    float pullDepthLocal = pullFrac * p.maxPullDist;
    float velTermLocal   = (p.signedVel >= 0.0)
                         ? (p.signedVel * p.velPullFactor)
                         : (p.signedVel * p.velPullFactor * p.pushInStrength);

    float signedDispLocal = ((pullDepthLocal * p.pullLatch) + velTermLocal) * radiusScale;
    signedDispLocal = clamp(signedDispLocal, -p.maxPullDist * 0.45, p.maxPullDist * 1.25);
    float signedDispWS = signedDispLocal * avatarScale;

    float localExponent = p.falloffPower * lerp(0.65, 2.20, mw.stiffness);
    float axialWeight   = pow(smoothstep(0.0, 1.0, mw.pull), localExponent);
    float3 axialOffset  = pullAxisWS * (signedDispWS * axialWeight);

    float3 relVec    = basePosWS - sockOriginWS;
    float3 radialVec = relVec - pullAxisWS * dot(relVec, pullAxisWS);
    float  r0        = length(radialVec) + 1e-5;

    float maxPullWS   = max(1e-4, p.maxPullDist * avatarScale);
    float outwardFrac = saturate(signedDispWS / maxPullWS);
    float pinchAlpha  = saturate(p.pullLatch) * mw.pinch * p.pinchStrength * outwardFrac;
    float newR        = lerp(r0, targetRadiusWS, pinchAlpha);
    float3 radialOffset = (radialVec / r0) * (newR - r0);

    return basePosWS + axialOffset + radialOffset;
}

// 5. 单点变形世界坐标求值（在 Domain Shader 中供主点与重心差分邻近点共同调用）
inline float3 SpsTugEvaluatePointWS(
    float3 posWS0, float3 posWS1, float3 posWS2,
    float3 nrmWS0, float3 nrmWS1, float3 nrmWS2,
    float4 maskSample,
    float3 bary,
    float4x4 objToWorld,
    SpsTugParams p)
{
    float3 linearPosWS = posWS0 * bary.x + posWS1 * bary.y + posWS2 * bary.z;
    SpsTugMaskWeights mw = SpsTugDecodeMask(maskSample, p.maskChannelMode);

    // 仅在遮罩覆盖区内渐入 Phong 平滑，确保与未细分的原始身体网格边界 100% 重合无裂痕
    float3 c0 = SpsTugProjectOntoPlane(linearPosWS, posWS0, nrmWS0);
    float3 c1 = SpsTugProjectOntoPlane(linearPosWS, posWS1, nrmWS1);
    float3 c2 = SpsTugProjectOntoPlane(linearPosWS, posWS2, nrmWS2);
    float3 phongPosWS = c0 * bary.x + c1 * bary.y + c2 * bary.z;
    float3 basePosWS  = lerp(linearPosWS, phongPosWS, p.phongStrength * saturate(mw.tess * 2.0));

    float activeMag = abs(p.pullLatch) + abs(p.signedVel);
    if (activeMag <= 1e-5 || (mw.pull <= 1e-5 && mw.pinch <= 1e-5))
    {
        return basePosWS;
    }

    float3 sockOriginWS, pullAxisWS;
    float  avatarScale, targetRadiusWS;
    SpsTugResolveTargetWS(objToWorld, p, sockOriginWS, pullAxisWS, avatarScale, targetRadiusWS);

    // 按粗细缩放幅度系数
    float radiusScale = lerp(1.0, saturate(p.plugRadius / max(1e-4, p.refPlugRadius)), p.scaleByRadius);

    // 轴向位移量支持正值（拔出牵引）与轻微负值（脱离瞬间过冲果冻回震或推入微陷）
    float pullSpan       = max(1e-4, p.releaseDepth - p.startPullDepth);
    float pullFrac       = saturate((p.depth - p.startPullDepth) / pullSpan);
    float pullDepthLocal = pullFrac * p.maxPullDist;
    float velTermLocal   = (p.signedVel >= 0.0)
                         ? (p.signedVel * p.velPullFactor)
                         : (p.signedVel * p.velPullFactor * p.pushInStrength);

    // 注意：p.pullLatch 在回弹过冲曲线阶段可短暂取轻微负值（如 -0.12），从而自然驱动向内回震！
    float signedDispLocal = ((pullDepthLocal * p.pullLatch) + velTermLocal) * radiusScale;
    signedDispLocal = clamp(signedDispLocal, -p.maxPullDist * 0.45, p.maxPullDist * 1.25);
    float signedDispWS = signedDispLocal * avatarScale;

    // 1. 轴向悬链线衰减牵引
    float localExponent = p.falloffPower * lerp(0.65, 2.20, mw.stiffness);
    float axialWeight   = pow(smoothstep(0.0, 1.0, mw.pull), localExponent);
    float3 axialOffset  = pullAxisWS * (signedDispWS * axialWeight);

    // 2. 唇缘径向收束包裹（仅在正向拉出时收口贴合 Plug 圆柱面）
    float3 relVec    = basePosWS - sockOriginWS;
    float3 radialVec = relVec - pullAxisWS * dot(relVec, pullAxisWS);
    float  r0        = length(radialVec) + 1e-5;

    float maxPullWS   = max(1e-4, p.maxPullDist * avatarScale);
    float outwardFrac = saturate(signedDispWS / maxPullWS);
    float pinchAlpha  = saturate(p.pullLatch) * mw.pinch * p.pinchStrength * outwardFrac;
    float newR        = lerp(r0, targetRadiusWS, pinchAlpha);
    float3 radialOffset = (radialVec / r0) * (newR - r0);

    return basePosWS + axialOffset + radialOffset;
}

#endif // SPS_SOCKET_TUG_CORE_INCLUDED
