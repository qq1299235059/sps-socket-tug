// 由 SPS Socket Tug 在构建期复制到内容寻址缓存目录后再由 lilToon 的细分 domain 使用。
// 作用：把「SPS Socket 拔出形变」桥接到 lilToon 自带的细分管线，只改 positionOS，
//      光照 / 描边 / MatCap / 阴影全部仍由 lilToon 原着色器执行，因此与原材质 100% 同源。
#ifndef SPS_TUG_LILTOON_DEFORM_INCLUDED
#define SPS_TUG_LILTOON_DEFORM_INCLUDED

#include "Packages/com.vrc.sps-socket-tug/Shaders/Includes/SpsSocketTugCore.hlsl"

sampler2D _StretchMaskTex;
float _SPSPullLatch;
float _SPSDepth;
float _SPSPlugRadius;
float _SPSSignedVel;
float4 _SocketLocalOrigin;
float4 _SocketLocalAxis;
float _MaxPullDist;
float _StartPullDepth;
float _ReleaseDepth;
float _FalloffPower;
float _PinchStrength;
float _VelocityPullFactor;
float _PushInStrength;
float _RefPlugRadius;
float _ScaleByRadius;
float _MaskChannelMode;

inline SpsTugParams SpsTugLilToonBuildParams()
{
    SpsTugParams p;
    p.pullLatch         = _SPSPullLatch;
    p.depth             = _SPSDepth;
    p.plugRadius        = _SPSPlugRadius;
    p.signedVel         = _SPSSignedVel;
    p.maxPullDist       = _MaxPullDist;
    p.startPullDepth    = _StartPullDepth;
    p.releaseDepth      = _ReleaseDepth;
    p.falloffPower      = _FalloffPower;
    p.pinchStrength     = _PinchStrength;
    p.velPullFactor     = _VelocityPullFactor;
    p.pushInStrength    = _PushInStrength;
    p.refPlugRadius     = _RefPlugRadius;
    p.scaleByRadius     = _ScaleByRadius;
    p.maskChannelMode   = _MaskChannelMode;
    p.phongStrength     = 0.0;
    p.maxTessFactor     = 1.0;
    p.socketLocalOrigin = _SocketLocalOrigin.xyz;
    p.socketLocalAxis   = _SocketLocalAxis.xyz;
    return p;
}

inline float3 SpsTugLilToonDeformOS(float3 positionOS, float4 maskSample)
{
    float3 posWS = mul(unity_ObjectToWorld, float4(positionOS, 1.0)).xyz;
    float3 newWS = SpsTugEvaluatePointSimpleWS(posWS, maskSample, unity_ObjectToWorld, SpsTugLilToonBuildParams());
    return mul(unity_WorldToObject, float4(newWS, 1.0)).xyz;
}

#endif
