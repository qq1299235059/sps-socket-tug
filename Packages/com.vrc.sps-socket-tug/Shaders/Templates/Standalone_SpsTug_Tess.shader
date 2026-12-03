// =============================================================================
// Standalone_SpsTug_Tess.shader
// 路径 A：DX11 硬件曲面细分（Hull / Domain）独立变形着色器（Built-in RP / 目标 5.0）
//
// 设计目标
//  · 只在「遮罩覆盖的局部区域」按需动态细分：静止时细分因子恒为 1.0（零额外顶点、零开销），
//    拔出粘连激活瞬间才把遮罩区提升到 _MaxTessFactor 倍。
//  · 与未切分的身体子网格逐位（bit-exact）无缝：切分集合最外一圈顶点的遮罩为 0，
//    该处细分因子精确为 1.0、位移精确为 0（由 SPS_TUG_SEAL_MIN/MAX 双重保险）。
//  · 防裂口：每条共享边的细分因子只由该边的两个端点决定（SpsTugCalcSymmetricTessFactors 的
//    对称均值），相邻 Patch 计算出的结果逐位相同，绝不会出现 T 型裂缝。
//  · 变形数学、遮罩解码全部复用 SpsSocketTugCore.hlsl，保证与路径 B 的 CPU 求值同构。
//  · VR 单通道实例化立体：每个阶段都带 UNITY_VERTEX_INPUT_INSTANCE_ID / UNITY_VERTEX_OUTPUT_STEREO。
//
// Pass 注入范围（docs/04 §3）
//  · ForwardBase   ：必须细分（主光 / 环境光 / 阴影）
//  · ForwardAdd    ：必须细分（否则点光源高光与主网格重影）
//  · ShadowCaster  ：细分但只做位置变形（省掉两次差分采样）
//  · Meta          ：绝不提供（角色不参与静态光照烘焙；由 FallBack "Diffuse" 兜底）
// =============================================================================

Shader "Hidden/SpsSocketTug/Standalone Tessellated"
{
    Properties
    {
        // ---- 基础外观（尽可能贴近 Unity Standard / Unlit）----
        _BaseMap("Base Map (RGB) / Alpha (A)", 2D) = "white" {}
        _BaseColor("Base Color", Color) = (1, 1, 1, 1)
        _Cutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
        _Metallic("Metallic", Range(0.0, 1.0)) = 0.0
        _Smoothness("Smoothness", Range(0.0, 1.0)) = 0.4
        _Cull("Cull Mode", Float) = 2

        // ---- SPS Socket Tug 静态参数（构建期由 PathA 后端写入）----
        _StretchMaskTex("Stretch Mask (R Pull / G Pinch / B Tess / A Stiffness)", 2D) = "black" {}
        _SocketLocalOrigin("Socket Local Origin", Vector) = (0, 0, 0, 1)
        _SocketLocalAxis("Socket Local Axis", Vector) = (0, 0, 1, 0)
        _MaxPullDist("Max Pull Distance", Float) = 0.045
        _StartPullDepth("Start Pull Depth", Float) = -0.015
        _ReleaseDepth("Release Depth", Float) = 0.045
        _FalloffPower("Falloff Power", Float) = 1.65
        _PinchStrength("Pinch Strength", Float) = 0.85
        _VelPullFactor("Velocity Pull Factor", Float) = 0.015
        _PushInStrength("Push-In Strength", Float) = 0.35
        _RefPlugRadius("Reference Plug Radius", Float) = 0.025
        _ScaleByRadius("Scale By Radius", Float) = 1
        _MaxTessFactor("Max Tessellation Factor", Float) = 12
        _PhongStrength("Phong Strength", Float) = 0.35
        _MaskChannelMode("Mask Channel Mode (1 = RGBA Decoded)", Float) = 1

        // ---- SPS Socket Tug 动态参数（由生成的 FX 层动画曲线实时驱动）----
        _SPSPullLatch("SPS Pull Latch", Float) = 0
        _SPSDepth("SPS Depth", Float) = 1
        _SPSPlugRadius("SPS Plug Radius", Float) = 0.02
        _SPSSignedVel("SPS Signed Velocity", Float) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "IgnoreProjector" = "True" }
        LOD 200
        Cull [_Cull]

        // =====================================================================
        // 所有 Pass 共享的声明与函数（Unity 会把这段原样拼进每个 Pass 的编译单元）
        // =====================================================================
        CGINCLUDE

        #include "UnityCG.cginc"
        #include "Lighting.cginc"
        #include "AutoLight.cginc"

        // 本包核心数学库：SpsTugDecodeMask / SpsTugCalcSymmetricTessFactors / SpsTugEvaluatePointWS
        #include "Packages/com.vrc.sps-socket-tug/Shaders/Includes/SpsSocketTugCore.hlsl"

        sampler2D _BaseMap;
        float4 _BaseMap_ST;
        fixed4 _BaseColor;
        float _Cutoff;
        float _Metallic;
        float _Smoothness;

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

        // 外圈密封阈值：
        //  · SPS_TUG_SEAL_MIN 必须严格大于 C# 侧 SubmeshIsolationProcessor.ActiveTessEpsilon(0.001)，
        //    这样缓冲环顶点（遮罩 <= 0.001）上的 seal 精确为 0，几何与静止区逐位重合。
        //  · SPS_TUG_SEAL_MAX 只是让变形从边界向内平滑铺开的一段窄过渡带。
        #define SPS_TUG_SEAL_MIN 0.0015
        #define SPS_TUG_SEAL_MAX 0.05

        // 重心坐标有限差分步长（用于重构漏斗曲面法线）
        #define SPS_TUG_BARY_EPS 0.02

        struct appdata
        {
            float4 vertex : POSITION;
            float3 normal : NORMAL;
            float2 uv : TEXCOORD0;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        // 细分控制点：顶点着色器输出 = Hull 输入 / 输出 = Domain 的 OutputPatch
        struct SpsTessVertex
        {
            float4 vertex : INTERNALTESSPOS;
            float3 normal : NORMAL;
            float2 uv : TEXCOORD0;
            float3 posWS : TEXCOORD1;
            float3 normalWS : TEXCOORD2;
            float tessMask : TEXCOORD3;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        // Hull 常量输出：三角面必须有 3 个边因子 + 1 个内部因子
        struct SpsTessFactors
        {
            float edge[3] : SV_TessFactor;
            float inside : SV_InsideTessFactor;
        };

        struct v2f_forward
        {
            float4 pos : SV_POSITION;
            float2 uv : TEXCOORD0;
            float3 worldPos : TEXCOORD1;
            float3 worldNormal : TEXCOORD2;
            UNITY_SHADOW_COORDS(3)
            UNITY_FOG_COORDS(4)
            UNITY_VERTEX_OUTPUT_STEREO
        };

        struct v2f_shadow
        {
            // 注意：V2F_SHADOW_CASTER = V2F_SHADOW_CASTER_NOPOS + UNITY_POSITION(pos)，
            // 而 UNITY_POSITION(pos) 展开后不带分号，因此这里的分号必须显式写出。
            V2F_SHADOW_CASTER;
            float2 uv : TEXCOORD1;
            UNITY_VERTEX_OUTPUT_STEREO
        };

        // 把三个控制点打包成便于传参的局部结构（避免把 OutputPatch 传给辅助函数）
        struct SpsPatch
        {
            float3 posWS[3];
            float3 nrmWS[3];
            float2 uv[3];
            float tess[3];
        };

        inline SpsPatch SpsBuildPatch(SpsTessVertex a, SpsTessVertex b, SpsTessVertex c)
        {
            SpsPatch sp;
            sp.posWS[0] = a.posWS;
            sp.posWS[1] = b.posWS;
            sp.posWS[2] = c.posWS;
            sp.nrmWS[0] = a.normalWS;
            sp.nrmWS[1] = b.normalWS;
            sp.nrmWS[2] = c.normalWS;
            sp.uv[0] = a.uv;
            sp.uv[1] = b.uv;
            sp.uv[2] = c.uv;
            sp.tess[0] = a.tessMask;
            sp.tess[1] = b.tessMask;
            sp.tess[2] = c.tessMask;
            return sp;
        }

        inline SpsTugParams SpsBuildParams()
        {
            SpsTugParams p;
            p.pullLatch = _SPSPullLatch;
            p.depth = _SPSDepth;
            p.plugRadius = _SPSPlugRadius;
            p.signedVel = _SPSSignedVel;
            p.maxPullDist = _MaxPullDist;
            p.startPullDepth = _StartPullDepth;
            p.releaseDepth = _ReleaseDepth;
            p.falloffPower = _FalloffPower;
            p.pinchStrength = _PinchStrength;
            p.velPullFactor = _VelPullFactor;
            p.pushInStrength = _PushInStrength;
            p.refPlugRadius = max(1e-4, _RefPlugRadius);
            p.scaleByRadius = _ScaleByRadius;
            p.maskChannelMode = _MaskChannelMode;
            p.phongStrength = _PhongStrength;
            p.maxTessFactor = max(1.0, _MaxTessFactor);
            p.socketLocalOrigin = _SocketLocalOrigin.xyz;
            p.socketLocalAxis = _SocketLocalAxis.xyz;
            return p;
        }

        inline float2 SpsBaryUv(SpsPatch sp, float3 bary)
        {
            return sp.uv[0] * bary.x + sp.uv[1] * bary.y + sp.uv[2] * bary.z;
        }

        inline float3 SpsBaryLinearPosWS(SpsPatch sp, float3 bary)
        {
            return sp.posWS[0] * bary.x + sp.posWS[1] * bary.y + sp.posWS[2] * bary.z;
        }

        // 密封后的世界坐标求值：
        //  · seal == 0（外圈缓冲环 / 静止区）时直接返回未变形的位置，一个字节都不动；
        //  · seal == 1 时返回完整的悬链线牵引 + 唇缘收束 + Phong 平滑结果。
        inline float3 SpsEvaluateSealedWS(
            SpsPatch sp,
            float3 bary,
            float4 maskSample,
            SpsTugParams p,
            out float seal)
        {
            float tessBary = sp.tess[0] * bary.x + sp.tess[1] * bary.y + sp.tess[2] * bary.z;
            seal = smoothstep(SPS_TUG_SEAL_MIN, SPS_TUG_SEAL_MAX, tessBary);

            float3 linearPosWS = SpsBaryLinearPosWS(sp, bary);
            if (seal <= 0.0)
            {
                return linearPosWS;
            }

            float3 deformedPosWS = SpsTugEvaluatePointWS(
                sp.posWS[0], sp.posWS[1], sp.posWS[2],
                sp.nrmWS[0], sp.nrmWS[1], sp.nrmWS[2],
                maskSample, bary, unity_ObjectToWorld, p);

            return lerp(linearPosWS, deformedPosWS, seal);
        }

        // 重心坐标偏移并安全投影回单纯形（避免出现负权重导致遮罩采样越界）
        inline float3 SpsOffsetBary(float3 bary, float3 delta, float eps)
        {
            float3 b = saturate(bary + delta * eps);
            float sum = b.x + b.y + b.z;
            return b / max(1e-4, sum);
        }

        inline float3 SpsReconstructNormalWS(
            SpsPatch sp,
            float3 bary,
            float3 finalPosWS,
            float3 interpNormalWS,
            SpsTugParams p,
            float seal)
        {
            float3 baseNormalWS = normalize(interpNormalWS + 1e-8);
            if (seal <= 0.0)
            {
                return baseNormalWS;
            }

            float3 baryA = SpsOffsetBary(bary, float3(1.0, -1.0, 0.0), SPS_TUG_BARY_EPS);
            float3 baryB = SpsOffsetBary(bary, float3(0.0, 1.0, -1.0), SPS_TUG_BARY_EPS);

            float sealA;
            float sealB;
            float3 posA = SpsEvaluateSealedWS(sp, baryA, tex2Dlod(_StretchMaskTex, float4(SpsBaryUv(sp, baryA), 0.0, 0.0)), p, sealA);
            float3 posB = SpsEvaluateSealedWS(sp, baryB, tex2Dlod(_StretchMaskTex, float4(SpsBaryUv(sp, baryB), 0.0, 0.0)), p, sealB);

            float3 n = cross(posA - finalPosWS, posB - finalPosWS);
            float lenSq = dot(n, n);
            if (lenSq <= 1e-16)
            {
                return baseNormalWS;
            }

            n *= rsqrt(lenSq);
            return dot(n, baseNormalWS) < 0.0 ? -n : n;
        }

        // 兼容 Unity 的 UNITY_TRANSFER_SHADOW 宏（其内部会引用名为 v 的顶点输入变量）。
        inline void SpsTransferShadowCompat(inout v2f_forward o, float3 worldPos, float2 uvCoord)
        {
            appdata v;
            UNITY_INITIALIZE_OUTPUT(appdata, v);
            v.vertex = mul(unity_WorldToObject, float4(worldPos, 1.0));
            UNITY_TRANSFER_SHADOW(o, uvCoord);
        }

        // 三段柔和阶调：保留 toon 的形体感，同时刻意让曲线均值贴近 Lambert，
        // 避免「拉伸区比旁边用 Standard 渲染的身体明显偏亮/偏暗」。
        // 三段权重 0.30 / 0.40 / 0.30 之和为 1.0，ndl 为 1 时输出精确为 1.0。
        inline float SpsToonRamp(float ndl)
        {
            float a = smoothstep(0.00, 0.12, ndl);
            float b = smoothstep(0.32, 0.52, ndl);
            float c = smoothstep(0.72, 0.92, ndl);
            return saturate(a * 0.30 + b * 0.40 + c * 0.30);
        }

        inline float3 SpsBlinnSpecular(float3 nrm, float3 lightDir, float3 viewDir)
        {
            float smoothness = saturate(_Smoothness);
            float specExponent = exp2(10.0 * smoothness + 1.0);
            float3 halfDir = normalize(lightDir + viewDir);
            float blinn = pow(saturate(dot(nrm, halfDir)), specExponent);
            float3 specTint = lerp(0.04, 1.0, saturate(_Metallic));
            return specTint * blinn * lerp(0.03, 0.35, smoothness);
        }

        // ---------------------------------------------------------------------
        // 顶点阶段：打包控制点（遮罩 Tess 通道在这里采样一次，供 Hull 计算细分因子）
        // ---------------------------------------------------------------------
        SpsTessVertex SpsTessVert(appdata v)
        {
            SpsTessVertex o;
            UNITY_INITIALIZE_OUTPUT(SpsTessVertex, o);
            UNITY_SETUP_INSTANCE_ID(v);
            UNITY_TRANSFER_INSTANCE_ID(v, o);

            o.vertex = v.vertex;
            o.normal = v.normal;
            o.uv = v.uv;
            o.posWS = mul(unity_ObjectToWorld, v.vertex).xyz;
            o.normalWS = UnityObjectToWorldNormal(v.normal);

            SpsTugMaskWeights mw = SpsTugDecodeMask(
                tex2Dlod(_StretchMaskTex, float4(v.uv, 0.0, 0.0)), _MaskChannelMode);
            o.tessMask = saturate(mw.tess);

            return o;
        }

        // ---------------------------------------------------------------------
        // Hull 常量函数：细分因子只由「本边两个端点」的对称均值决定 → 相邻 Patch 逐位一致，永不裂缝
        // ---------------------------------------------------------------------
        SpsTessFactors SpsTessHullConst(InputPatch<SpsTessVertex, 3> patch)
        {
            SpsTessFactors f;

            // 激活信号：锁存值与有符号速度任一非零才开启细分，否则所有因子精确为 1.0
            float activeSignal = abs(_SPSPullLatch) + abs(_SPSSignedVel);
            float maxTess = max(1.0, _MaxTessFactor);

            SpsTugCalcSymmetricTessFactors(
                patch[0].tessMask,
                patch[1].tessMask,
                patch[2].tessMask,
                activeSignal,
                maxTess,
                f.edge[0], f.edge[1], f.edge[2], f.inside);

            return f;
        }

        [UNITY_domain("tri")]
        [UNITY_partitioning("fractional_odd")]
        [UNITY_outputtopology("triangle_cw")]
        [UNITY_patchconstantfunc("SpsTessHullConst")]
        [UNITY_outputcontrolpoints(3)]
        SpsTessVertex SpsTessHull(InputPatch<SpsTessVertex, 3> patch, uint id : SV_OutputControlPointID)
        {
            return patch[id];
        }

        // ---------------------------------------------------------------------
        // Domain（前向 Pass）：变形 + 有限差分法线 + 阴影/雾坐标
        // ---------------------------------------------------------------------
        [UNITY_domain("tri")]
        v2f_forward SpsTessDomainForward(
            SpsTessFactors factors,
            const OutputPatch<SpsTessVertex, 3> patch,
            float3 bary : SV_DomainLocation)
        {
            v2f_forward o;
            UNITY_INITIALIZE_OUTPUT(v2f_forward, o);
            UNITY_SETUP_INSTANCE_ID(patch[0]);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

            SpsPatch sp = SpsBuildPatch(patch[0], patch[1], patch[2]);
            SpsTugParams p = SpsBuildParams();

            float2 uv = SpsBaryUv(sp, bary);
            float4 maskSample = tex2Dlod(_StretchMaskTex, float4(uv, 0.0, 0.0));

            float seal;
            float3 posWS = SpsEvaluateSealedWS(sp, bary, maskSample, p, seal);

            // 直接保留模型原始插值法线，避免破坏角色原始平滑法线产生异常阴影
            float3 interpNormalWS = sp.nrmWS[0] * bary.x + sp.nrmWS[1] * bary.y + sp.nrmWS[2] * bary.z;
            float3 normalWS = normalize(interpNormalWS + 1e-8);

            o.uv = TRANSFORM_TEX(uv, _BaseMap);
            o.worldPos = posWS;
            o.worldNormal = normalWS;
            o.pos = mul(UNITY_MATRIX_VP, float4(posWS, 1.0));

            SpsTransferShadowCompat(o, posWS, uv);
            UNITY_TRANSFER_FOG(o, o.pos);

            return o;
        }

        // ---------------------------------------------------------------------
        // Domain（阴影 Pass）：只做位置变形（省两次遮罩采样与法线重构）
        // ---------------------------------------------------------------------
        [UNITY_domain("tri")]
        v2f_shadow SpsTessDomainShadow(
            SpsTessFactors factors,
            const OutputPatch<SpsTessVertex, 3> patch,
            float3 bary : SV_DomainLocation)
        {
            v2f_shadow o;
            UNITY_INITIALIZE_OUTPUT(v2f_shadow, o);
            UNITY_SETUP_INSTANCE_ID(patch[0]);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

            SpsPatch sp = SpsBuildPatch(patch[0], patch[1], patch[2]);
            SpsTugParams p = SpsBuildParams();

            float2 uv = SpsBaryUv(sp, bary);
            float4 maskSample = tex2Dlod(_StretchMaskTex, float4(uv, 0.0, 0.0));

            float seal;
            float3 posWS = SpsEvaluateSealedWS(sp, bary, maskSample, p, seal);

            float4 clipPos = mul(UNITY_MATRIX_VP, float4(posWS, 1.0));
            o.uv = TRANSFORM_TEX(uv, _BaseMap);
            // 与 Unity 内置 ShadowCaster 完全一致的分支：只有「旧式点光源立方体阴影」才写 vec，
            // 现代平台（D3D11 上 SHADOWS_CUBE_IN_DEPTH_TEX 恒定义）走下面的普通深度分支。
            #if defined(SHADOWS_CUBE) && !defined(SHADOWS_CUBE_IN_DEPTH_TEX)
                o.vec = posWS - _LightPositionRange.xyz;
                o.pos = clipPos;
            #else
                o.pos = UnityApplyLinearShadowBias(clipPos);
            #endif

            return o;
        }

        // ---------------------------------------------------------------------
        // 片元：ForwardBase
        // ---------------------------------------------------------------------
        float4 SpsFragForwardBase(v2f_forward i) : SV_Target
        {
            float4 texel = tex2D(_BaseMap, i.uv) * _BaseColor;

            #ifdef _ALPHATEST_ON
            clip(texel.a - _Cutoff);
            #endif

            float4 result;

            #ifdef _SPS_UNLIT
            result = float4(texel.rgb, texel.a);
            #else
            float3 nrm = normalize(i.worldNormal);
            float3 lightDir = normalize(UnityWorldSpaceLightDir(i.worldPos));
            float3 viewDir = normalize(UnityWorldSpaceViewDir(i.worldPos));

            float ndl = saturate(dot(nrm, lightDir));
            float attenuation = UNITY_SHADOW_ATTENUATION(i, i.worldPos);

            float3 diffuse = texel.rgb * _LightColor0.rgb * (SpsToonRamp(ndl) * attenuation);
            float3 ambient = ShadeSH9(float4(nrm, 1.0)) * texel.rgb;
            float3 specular = _LightColor0.rgb * (SpsBlinnSpecular(nrm, lightDir, viewDir) * attenuation);

            result = float4(diffuse + ambient + specular, texel.a);
            #endif

            UNITY_APPLY_FOG(i.fogCoord, result);
            return result;
        }

        // ---------------------------------------------------------------------
        // 片元：ForwardAdd（逐像素累加的附加光源）
        // ---------------------------------------------------------------------
        float4 SpsFragForwardAdd(v2f_forward i) : SV_Target
        {
            float4 texel = tex2D(_BaseMap, i.uv) * _BaseColor;

            #ifdef _ALPHATEST_ON
            clip(texel.a - _Cutoff);
            #endif

            #ifdef _SPS_UNLIT
            return float4(0.0, 0.0, 0.0, 0.0);
            #else
            float3 nrm = normalize(i.worldNormal);
            float3 lightDir = normalize(UnityWorldSpaceLightDir(i.worldPos));
            float3 viewDir = normalize(UnityWorldSpaceViewDir(i.worldPos));

            UNITY_LIGHT_ATTENUATION(lightAttenuation, i, i.worldPos);

            float ndl = saturate(dot(nrm, lightDir));
            float3 diffuse = texel.rgb * _LightColor0.rgb * (SpsToonRamp(ndl) * lightAttenuation);
            float3 specular = _LightColor0.rgb * (SpsBlinnSpecular(nrm, lightDir, viewDir) * lightAttenuation);

            float4 result = float4(diffuse + specular, 0.0);
            UNITY_APPLY_FOG_COLOR(i.fogCoord, result, fixed4(0.0, 0.0, 0.0, 0.0));
            return result;
            #endif
        }

        // ---------------------------------------------------------------------
        // 片元：ShadowCaster
        // ---------------------------------------------------------------------
        float4 SpsFragShadow(v2f_shadow i) : SV_Target
        {
            // Alpha 裁剪材质的投影必须同样裁掉镂空区域，否则拉伸区会投出一整块实心阴影
            #ifdef _ALPHATEST_ON
            clip(tex2D(_BaseMap, i.uv).a * _BaseColor.a - _Cutoff);
            #endif

            SHADOW_CASTER_FRAGMENT(i);
        }

        ENDCG

        // =====================================================================
        // Pass 1：ForwardBase
        // =====================================================================
        Pass
        {
            Name "FORWARD"
            Tags { "LightMode" = "ForwardBase" }

            CGPROGRAM
            #pragma target 5.0
            #pragma vertex SpsTessVert
            #pragma hull SpsTessHull
            #pragma domain SpsTessDomainForward
            #pragma fragment SpsFragForwardBase

            #pragma multi_compile_fwdbase
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #pragma multi_compile_local _ _ALPHATEST_ON
            #pragma multi_compile_local _ _SPS_UNLIT
            ENDCG
        }

        // =====================================================================
        // Pass 2：ForwardAdd（必须与 ForwardBase 使用完全相同的细分与变形，
        // 否则点光源照亮区域会和主网格错位重影）
        // =====================================================================
        Pass
        {
            Name "FORWARD_DELTA"
            Tags { "LightMode" = "ForwardAdd" }
            Blend One One
            ZWrite Off

            CGPROGRAM
            #pragma target 5.0
            #pragma vertex SpsTessVert
            #pragma hull SpsTessHull
            #pragma domain SpsTessDomainForward
            #pragma fragment SpsFragForwardAdd

            #pragma multi_compile_fwdadd
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #pragma multi_compile_local _ _ALPHATEST_ON
            #pragma multi_compile_local _ _SPS_UNLIT
            ENDCG
        }

        // =====================================================================
        // Pass 3：ShadowCaster（位置变形，轮廓与主网格完全一致）
        // =====================================================================
        Pass
        {
            Name "SHADOWCASTER"
            Tags { "LightMode" = "ShadowCaster" }

            CGPROGRAM
            #pragma target 5.0
            #pragma vertex SpsTessVert
            #pragma hull SpsTessHull
            #pragma domain SpsTessDomainShadow
            #pragma fragment SpsFragShadow

            #pragma multi_compile_shadowcaster
            #pragma multi_compile_instancing
            #pragma multi_compile_local _ _ALPHATEST_ON
            ENDCG
        }
    }

    FallBack "Diffuse"
}
