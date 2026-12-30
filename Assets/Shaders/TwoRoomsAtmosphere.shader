Shader "WolfMini/Two Rooms Atmosphere"
{
    Properties
    {
        _SunScatter ("Sunlight scattering", Range(0,0.12)) = 0.009
        _LocalScatter ("Lamp scattering", Range(0,0.01)) = 0.001
        _MaxDistance ("Maximum distance (m)", Range(1,40)) = 19
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            Blend One One
            ColorMask RGB
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Scatter
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            #include "TwoRoomsHaze.hlsl"

            #if defined(SHADER_API_METAL)
                TEXTURE2D_FLOAT(_TRHazeMask);
                float _TRHazeSteps;
            #endif

            CBUFFER_START(UnityPerMaterial)
                float _SunScatter, _LocalScatter, _MaxDistance;
            CBUFFER_END

            float4 _ScatteringParams; // pixel scale xy, sun samples z, haze strength w

            float4 Vert(uint id : SV_VertexID) : SV_POSITION
            {
                return GetFullScreenTriangleVertexPosition(id);
            }

            float4 Scatter(float4 positionCS : SV_POSITION) : SV_Target
            {
                float2 uv = GetNormalizedScreenSpaceUV(positionCS.xy * _ScatteringParams.xy);
                float raw = SampleSceneDepth(uv);
                #if !UNITY_REVERSED_Z
                    raw = lerp(UNITY_NEAR_CLIP_VALUE, 1, raw);
                #endif
                float3 eye = GetCameraPositionWS();
                float3 segment = ComputeWorldSpacePosition(uv, raw, UNITY_MATRIX_I_VP) - eye;
                float3 ray = normalize(segment);
                float end = min(_MaxDistance, length(segment));
                float3 value = 0;

                int steps = (int)_ScatteringParams.z;
                // _TRSunSteps 0: surfaces may be ray traced while the haze reads the shadow maps.
                bool tracedHaze = _TRRayShadows > 0.5 && _TRSunSteps > 0;
                if (tracedHaze) steps = (int)_TRSunSteps;
                bool useHazeMask = false;
                float litSteps = 0;
                #if defined(SHADER_API_METAL)
                    float4 haze = 0;
                    if (tracedHaze && _TRHazeSteps == steps)
                    {
                        haze = LOAD_TEXTURE2D(_TRHazeMask, (uint2)positionCS.xy);
                        // w stores 64 * (lit steps + 1) + segment length in metres.
                        float code = floor(haze.w / 64);
                        litSteps = code - 1;
                        useHazeMask = code >= 1 && litSteps <= steps &&
                            abs(haze.w - code * 64 - end) < max(.002, end * .0005);
                    }
                #endif

                // Integrate only the visible stretch of each ray.
                bool sunHaze = tracedHaze;
                #if defined(_MAIN_LIGHT_SHADOWS) || defined(_MAIN_LIGHT_SHADOWS_CASCADE)
                    sunHaze = true;
                #endif
                if (sunHaze)
                {
                    Light sun = GetMainLight();
                    float dt = end / steps;
                    float illuminated = 0;
                    if (useHazeMask)
                        illuminated = litSteps;
                    else
                    {
                        float jitter = TRHazeJitter(positionCS.xy, _ScatteringParams.x > 1.0);
                        [loop] for (int j = 0; j < steps; ++j)
                        {
                            float3 p = eye + ray * ((j + jitter) * dt);
                            if (tracedHaze) { if (any(sun.color > 0)) illuminated += TRTrace(p, sun.direction, 1000); }
                            else illuminated += SampleMainLightRealtimeShadow(TransformWorldToShadowCoord(p, false), false);
                        }
                    }
                    float phase = .21 + .79 * pow(saturate(dot(ray,sun.direction)), 4.0);
                    value += sun.color * (illuminated * dt * phase * _SunScatter * _ScatteringParams.w);
                }

                // Approximate single scattering near a punctual source by integrating
                // its inverse-square falloff and testing visibility near the peak.
                #if USE_CLUSTER_LIGHT_LOOP
                    InputData inputData = (InputData)0;
                    inputData.positionWS = eye + ray * (.5 * end);
                    inputData.normalizedScreenSpaceUV = uv;
                    LIGHT_LOOP_BEGIN(0)
                        float3 v = _AdditionalLightsPosition[lightIndex].xyz - eye;
                        float t = dot(v, ray);
                        float3 offset = v - t * ray;
                        float h = sqrt(dot(offset, offset) + .025);
                        float3 samplePos = eye + ray * clamp(t - h * .33, 0, end);
                        bool fromMask = false;
                        #if defined(SHADER_API_METAL)
                            fromMask = useHazeMask && lightIndex < (uint)_TRMetalParams.z;
                        #endif
                        // With rays on, GetAdditionalLight traces; the haze without rays reads the map.
                        bool fromMap = _TRRayShadows > 0.5 && !tracedHaze;
                        Light lamp = GetAdditionalLight(lightIndex, samplePos, half4(1,1,1,1), !fromMask && !fromMap);
                        if (fromMap)
                            lamp.shadowAttenuation = AdditionalLightShadow(lightIndex, samplePos, lamp.direction,
                                half4(1,1,1,1), _AdditionalLightsOcclusionProbes[lightIndex], true);
                        #if defined(SHADER_API_METAL)
                            if (fromMask)
                            {
                                uint slot = (uint)lightIndex + 1u;
                                lamp.shadowAttenuation = ((uint)haze[slot / 22u] >> (slot % 22u)) & 1u;
                            }
                        #endif
                        float3 delta = _AdditionalLightsPosition[lightIndex].xyz - samplePos;
                        float rangeWeight = saturate(lamp.distanceAttenuation * dot(delta, delta));
                        // Limit the dense local haze to the immediate vicinity of the light.
                        float integral = (atan((end - t) / h) + atan(t / h)) / (h * (1 + 1.85 * h * h));
                        value += lamp.color * (lamp.shadowAttenuation * rangeWeight * integral * _LocalScatter * _ScatteringParams.w);
                    LIGHT_LOOP_END
                #endif
                // Scattering uses the original light power before URP 17.7 normalization.
                return float4(value * PI * GetPreExposureMultiplier(), 0);
            }
            ENDHLSL
        }

        Pass
        {
            Cull Off ZWrite Off ZTest Always
            Blend One One
            ColorMask RGB
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Composite
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            half4 Composite(Varyings input) : SV_Target
            {
                // Integrate a 4x4 footprint at the exact subpixel position.
                // Pair neighbouring texels with bilinear taps, also for odd sizes.
                float2 texel = _BlitTexture_TexelSize.xy;
                float2 f = frac(input.texcoord * _BlitTexture_TexelSize.zw);
                float2 centre = input.texcoord + (.5 - f) * texel;
                float2 lo = 2.0 - f;
                float2 hi = 1.0 + f;
                float2 uv[3] = { centre - (2.0 - rcp(lo)) * texel, centre,
                                 centre + (2.0 - rcp(hi)) * texel };
                float2 w[3] = { lo, float2(1,1), hi };
                float3 sum = 0;
                [unroll] for (int y = 0; y < 3; ++y)
                [unroll] for (int x = 0; x < 3; ++x)
                {
                    float2 tap = float2(uv[x].x, uv[y].y);
                    sum += (w[x].x * w[y].y) * SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, tap).rgb;
                }
                return half4(sum * (1.0 / 16.0), 0);
            }
            ENDHLSL
        }
    }
}
