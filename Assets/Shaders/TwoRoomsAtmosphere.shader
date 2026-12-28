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

            CBUFFER_START(UnityPerMaterial)
                float _SunScatter, _LocalScatter, _MaxDistance;
            CBUFFER_END

            float4 _ScatteringParams; // pixel scale xy, sun samples z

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

                // Integrate only the visible stretch of each ray. Moving blockers and
                // the bars of the window are read from the current directional map.
                bool sunHaze = _TRRayShadows > 0.5;
                #if defined(_MAIN_LIGHT_SHADOWS) || defined(_MAIN_LIGHT_SHADOWS_CASCADE)
                    sunHaze = true;
                #endif
                if (sunHaze)
                {
                    Light sun = GetMainLight();
                    int steps = (int)_ScatteringParams.z;
                    if (_TRRayShadows > 0.5 && _TRSunSteps > 0) steps = (int)_TRSunSteps;
                    float dt = end / steps;
                    float2 noiseUV = positionCS.xy + 5.588 * floor(frac(_Time.y * 7.5) * 8);
                    float jitter = frac(52.982 * frac(dot(noiseUV, float2(.06711056,.00583715))));
                    if (_ScatteringParams.x > 1.0)
                    {
                        // Each 4x4 footprint gets all 16 ray offsets. Permute the
                        // Bayer ranks over time so a fixed grid cannot imprint on the beam.
                        uint2 pixel = (uint2)positionCS.xy;
                        uint2 bits = uint2(pixel.x ^ pixel.y, pixel.y);
                        uint rank = ((bits.x & 1u) << 3) | ((bits.y & 1u) << 2)
                                  | (bits.x & 2u) | ((bits.y & 2u) >> 1);
                        uint phase = (uint)(frac(_Time.y * 3.75) * 16);
                        jitter = ((rank ^ ((phase * 11u) & 15u)) + jitter) / 16.0;
                    }
                    float illuminated = 0;
                    [loop] for (int j = 0; j < steps; ++j)
                    {
                        float3 p = eye + ray * ((j + jitter) * dt);
                        if (_TRRayShadows > 0.5) { if (any(sun.color > 0)) illuminated += TRTrace(p, sun.direction, 1000); }
                        else illuminated += SampleMainLightRealtimeShadow(TransformWorldToShadowCoord(p, false), false);
                    }
                    float phase = .21 + .79 * pow(saturate(dot(ray,sun.direction)), 4.0);
                    value += sun.color * (illuminated * dt * phase * _SunScatter);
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
                        Light lamp = GetAdditionalLight(lightIndex, samplePos, half4(1,1,1,1), true);
                        float3 delta = _AdditionalLightsPosition[lightIndex].xyz - samplePos;
                        float rangeWeight = saturate(lamp.distanceAttenuation * dot(delta, delta));
                        // Limit the dense local haze to the immediate vicinity of the light.
                        float integral = (atan((end - t) / h) + atan(t / h)) / (h * (1 + 1.85 * h * h));
                        value += lamp.color * (lamp.shadowAttenuation * rangeWeight * integral * _LocalScatter);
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
