// =============================================================================
// SpsTugPoiyomiTess.hlsl
// Poiyomi 9.x / 10.x（锁定版 & 解锁版）同源 DX11 硬件曲面细分包装器。
//
// 原理：
//   在每个 Poiyomi Pass（EarlyZ / Base / Add / Outline / ShadowCaster）内：
//   1. 将 #pragma vertex vert 替换为 spsTugPoiTessVert + spsTugPoiTessHull + spsTugPoiTessDomain；
//   2. 仅对遮罩过渡带（4m(1-m)）对称细分，静止时细分因子恒为 1.0（零额外开销）；
//   3. Domain 阶段严格保留模型原始插值法线（绝不破坏二次元角色手工平滑法线），
//      仅在遮罩区内对 vertex.xyz 执行与路径 B 同构的拉出形变（含外圈 0 位移水密密封）；
//   4. 将形变后的 appdata 交回 Poiyomi 原生 vert(appdata v)，光照/MatCap/描边/阴影/VR 立体 100% 同源。
// =============================================================================
#ifndef SPS_TUG_POIYOMI_TESS_INCLUDED
#define SPS_TUG_POIYOMI_TESS_INCLUDED

#include "Packages/com.vrc.sps-socket-tug/Shaders/Includes/SpsSocketTugCore.hlsl"

sampler2D _StretchMaskTex;
float4 _SocketLocalOrigin;
float4 _SocketLocalAxis;
float _MaxPullDist;
float _StartPullDepth;
float _ReleaseDepth;
float _FalloffPower;
float _PinchStrength;
float _VelPullFactor;
float _PushInStrength;
float _RefPlugRadius;
float _ScaleByRadius;
float _MaxTessFactor;
float _PhongStrength;
float _MaskChannelMode;
float _SPSPullLatch;
float _SPSDepth;
float _SPSPlugRadius;
float _SPSSignedVel;

#define SPS_POI_SEAL_MIN 0.0015
#define SPS_POI_SEAL_MAX 0.05

struct SpsTugPoiVertIn
{
    float4 vertex : POSITION;
    float3 normal : NORMAL;
    float4 tangent : TANGENT;
    float4 color : COLOR;
    float2 uv0 : TEXCOORD0;
    float2 uv1 : TEXCOORD1;
    float2 uv2 : TEXCOORD2;
    float2 uv3 : TEXCOORD3;
    #ifdef POI_PASS_MOTION_VECTORS
    float3 positionOld : TEXCOORD4;
    #if _ADD_PRECOMPUTED_VELOCITY
    float3 alembicMotionVector : TEXCOORD5;
    #endif
    #endif
    #ifdef POI_RAYMARCHING_DATA
    float4 poiBindPosition : TEXCOORD5;
    half4 poiBindNormal : TEXCOORD6;
    half4 poiBindTangent : TEXCOORD7;
    #endif
    uint vertexId : SV_VertexID;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct SpsTugPoiControlPoint
{
    float4 vertex : INTERNALTESSPOS;
    float3 normal : NORMAL;
    float4 tangent : TANGENT;
    float4 color : COLOR;
    float2 uv0 : TEXCOORD0;
    float2 uv1 : TEXCOORD1;
    float2 uv2 : TEXCOORD2;
    float2 uv3 : TEXCOORD3;
    #ifdef POI_PASS_MOTION_VECTORS
    float3 positionOld : TEXCOORD4;
    #if _ADD_PRECOMPUTED_VELOCITY
    float3 alembicMotionVector : TEXCOORD5;
    #endif
    #endif
    #ifdef POI_RAYMARCHING_DATA
    float4 poiBindPosition : TEXCOORD5;
    half4 poiBindNormal : TEXCOORD6;
    half4 poiBindTangent : TEXCOORD7;
    #endif
    uint vertexId : TEXCOORD8;
    float spsTessMask : TEXCOORD9;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct SpsTugPoiTessFactors
{
    float edge[3] : SV_TessFactor;
    float inside : SV_InsideTessFactor;
};

inline SpsTugParams SpsTugPoiBuildParams()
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
    p.velPullFactor     = _VelPullFactor;
    p.pushInStrength    = _PushInStrength;
    p.refPlugRadius     = max(1e-4, _RefPlugRadius);
    p.scaleByRadius     = _ScaleByRadius;
    p.maskChannelMode   = _MaskChannelMode;
    p.phongStrength     = _PhongStrength;
    p.maxTessFactor     = max(1.0, _MaxTessFactor);
    p.socketLocalOrigin = _SocketLocalOrigin.xyz;
    p.socketLocalAxis   = _SocketLocalAxis.xyz;
    return p;
}

SpsTugPoiControlPoint spsTugPoiTessVert(SpsTugPoiVertIn v)
{
    SpsTugPoiControlPoint o;
    UNITY_INITIALIZE_OUTPUT(SpsTugPoiControlPoint, o);
    UNITY_SETUP_INSTANCE_ID(v);
    UNITY_TRANSFER_INSTANCE_ID(v, o);

    o.vertex = v.vertex;
    o.normal = v.normal;
    o.tangent = v.tangent;
    o.color = v.color;
    o.uv0 = v.uv0;
    o.uv1 = v.uv1;
    o.uv2 = v.uv2;
    o.uv3 = v.uv3;
    #ifdef POI_PASS_MOTION_VECTORS
    o.positionOld = v.positionOld;
    #if _ADD_PRECOMPUTED_VELOCITY
    o.alembicMotionVector = v.alembicMotionVector;
    #endif
    #endif
    #ifdef POI_RAYMARCHING_DATA
    o.poiBindPosition = v.poiBindPosition;
    o.poiBindNormal = v.poiBindNormal;
    o.poiBindTangent = v.poiBindTangent;
    #endif
    o.vertexId = v.vertexId;

    SpsTugMaskWeights mw = SpsTugDecodeMask(
        tex2Dlod(_StretchMaskTex, float4(v.uv0.xy, 0.0, 0.0)), _MaskChannelMode);
    o.spsTessMask = saturate(mw.tess);

    return o;
}

SpsTugPoiTessFactors spsTugPoiTessHullConst(InputPatch<SpsTugPoiControlPoint, 3> patch)
{
    SpsTugPoiTessFactors f;
    float activeSignal = abs(_SPSPullLatch) + abs(_SPSSignedVel);
    float maxTess = max(1.0, _MaxTessFactor);

    SpsTugCalcSymmetricTessFactors(
        patch[0].spsTessMask,
        patch[1].spsTessMask,
        patch[2].spsTessMask,
        activeSignal,
        maxTess,
        f.edge[0], f.edge[1], f.edge[2], f.inside);

    return f;
}

[UNITY_domain("tri")]
[UNITY_partitioning("fractional_odd")]
[UNITY_outputtopology("triangle_cw")]
[UNITY_patchconstantfunc("spsTugPoiTessHullConst")]
[UNITY_outputcontrolpoints(3)]
SpsTugPoiControlPoint spsTugPoiTessHull(InputPatch<SpsTugPoiControlPoint, 3> patch, uint id : SV_OutputControlPointID)
{
    return patch[id];
}

[UNITY_domain("tri")]
VertexOut spsTugPoiTessDomain(
    SpsTugPoiTessFactors factors,
    const OutputPatch<SpsTugPoiControlPoint, 3> patch,
    float3 bary : SV_DomainLocation)
{
    appdata o;
    UNITY_INITIALIZE_OUTPUT(appdata, o);
    UNITY_SETUP_INSTANCE_ID(patch[0]);
    UNITY_TRANSFER_INSTANCE_ID(patch[0], o);

    float3 linearPosOS = patch[0].vertex.xyz * bary.x + patch[1].vertex.xyz * bary.y + patch[2].vertex.xyz * bary.z;
    float3 n0 = normalize(patch[0].normal + 1e-8);
    float3 n1 = normalize(patch[1].normal + 1e-8);
    float3 n2 = normalize(patch[2].normal + 1e-8);

    // 严格保留模型原始插值法线，不覆写二次元角色平滑法线
    o.normal = normalize(patch[0].normal * bary.x + patch[1].normal * bary.y + patch[2].normal * bary.z + 1e-8);
    o.tangent = patch[0].tangent * bary.x + patch[1].tangent * bary.y + patch[2].tangent * bary.z;
    o.color = patch[0].color * bary.x + patch[1].color * bary.y + patch[2].color * bary.z;
    o.uv0 = patch[0].uv0 * bary.x + patch[1].uv0 * bary.y + patch[2].uv0 * bary.z;
    o.uv1 = patch[0].uv1 * bary.x + patch[1].uv1 * bary.y + patch[2].uv1 * bary.z;
    o.uv2 = patch[0].uv2 * bary.x + patch[1].uv2 * bary.y + patch[2].uv2 * bary.z;
    o.uv3 = patch[0].uv3 * bary.x + patch[1].uv3 * bary.y + patch[2].uv3 * bary.z;

    #ifdef POI_PASS_MOTION_VECTORS
    o.positionOld = patch[0].positionOld * bary.x + patch[1].positionOld * bary.y + patch[2].positionOld * bary.z;
    #if _ADD_PRECOMPUTED_VELOCITY
    o.alembicMotionVector = patch[0].alembicMotionVector * bary.x + patch[1].alembicMotionVector * bary.y + patch[2].alembicMotionVector * bary.z;
    #endif
    #endif
    #ifdef POI_RAYMARCHING_DATA
    o.poiBindPosition = patch[0].poiBindPosition * bary.x + patch[1].poiBindPosition * bary.y + patch[2].poiBindPosition * bary.z;
    o.poiBindNormal = patch[0].poiBindNormal * bary.x + patch[1].poiBindNormal * bary.y + patch[2].poiBindNormal * bary.z;
    o.poiBindTangent = patch[0].poiBindTangent * bary.x + patch[1].poiBindTangent * bary.y + patch[2].poiBindTangent * bary.z;
    #endif
    o.vertexId = patch[0].vertexId;

    float tessBary = patch[0].spsTessMask * bary.x + patch[1].spsTessMask * bary.y + patch[2].spsTessMask * bary.z;
    float seal = smoothstep(SPS_POI_SEAL_MIN, SPS_POI_SEAL_MAX, tessBary);

    float3 finalPosOS = linearPosOS;
    if (seal > 0.0)
    {
        float4 maskSample = tex2Dlod(_StretchMaskTex, float4(o.uv0.xy, 0.0, 0.0));
        SpsTugParams p = SpsTugPoiBuildParams();

        // 可选 Phong 曲面平滑（仅在遮罩区内渐入，边界与未细分网格 100% 严密无缝）
        float3 baseOS = linearPosOS;
        if (p.phongStrength > 1e-4)
        {
            float3 c0 = SpsTugProjectOntoPlane(linearPosOS, patch[0].vertex.xyz, n0);
            float3 c1 = SpsTugProjectOntoPlane(linearPosOS, patch[1].vertex.xyz, n1);
            float3 c2 = SpsTugProjectOntoPlane(linearPosOS, patch[2].vertex.xyz, n2);
            float3 phongOS = c0 * bary.x + c1 * bary.y + c2 * bary.z;
            baseOS = lerp(linearPosOS, phongOS, saturate(p.phongStrength) * seal);
        }

        float3 posWS = mul(unity_ObjectToWorld, float4(baseOS, 1.0)).xyz;
        float3 newWS = SpsTugEvaluatePointSimpleWS(posWS, maskSample, unity_ObjectToWorld, p);
        float3 deformedOS = mul(unity_WorldToObject, float4(newWS, 1.0)).xyz;
        finalPosOS = lerp(linearPosOS, deformedOS, seal);
    }

    o.vertex = float4(finalPosOS, 1.0);
    return vert(o);
}

#endif // SPS_TUG_POIYOMI_TESS_INCLUDED
