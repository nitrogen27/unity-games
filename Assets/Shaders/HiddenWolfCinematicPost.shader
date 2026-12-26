Shader "Hidden/Wolf/CinematicPost"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _BloomTex ("Bloom", 2D) = "black" {}
    }

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag_prefilter
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float _BloomThreshold;
            float _BloomKnee;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            float Max3(float3 value)
            {
                return max(max(value.r, value.g), value.b);
            }

            float4 frag_prefilter(v2f i) : SV_Target
            {
                float3 color = max(tex2D(_MainTex, i.uv).rgb, 0.0);
                float brightness = Max3(color);
                float knee = max(_BloomThreshold * _BloomKnee, 0.0001);
                float soft = brightness - _BloomThreshold + knee;
                soft = clamp(soft, 0.0, 2.0 * knee);
                soft = soft * soft / (4.0 * knee + 0.0001);
                float contribution = max(soft, brightness - _BloomThreshold);
                return float4(color * contribution / max(brightness, 0.0001), 1.0);
            }
            ENDCG
        }

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag_blur
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            float2 _BlurDirection;
            float _BloomScatter;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            float4 frag_blur(v2f i) : SV_Target
            {
                float2 stepUv = _MainTex_TexelSize.xy * _BlurDirection * _BloomScatter;
                float3 color = tex2D(_MainTex, i.uv).rgb * 0.227027;
                color += tex2D(_MainTex, i.uv + stepUv * 1.384615).rgb * 0.316216;
                color += tex2D(_MainTex, i.uv - stepUv * 1.384615).rgb * 0.316216;
                color += tex2D(_MainTex, i.uv + stepUv * 3.230769).rgb * 0.070270;
                color += tex2D(_MainTex, i.uv - stepUv * 3.230769).rgb * 0.070270;
                return float4(color, 1.0);
            }
            ENDCG
        }

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag_composite
            #pragma multi_compile_local __ WOLF_ATRIUM
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            sampler2D _BloomTex;
            float4 _MainTex_TexelSize;
            float _Exposure;
            float _Contrast;
            float _BlackPoint;
            float _Saturation;
            float _LocalContrast;
            float _LocalRadius;
            float _ShadowLift;
            float _HighlightPunch;
            float _BloomIntensity;
            float _Vignette;
            float _WarmHighlights;
            float _CoolShadows;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            float Luma(float3 color)
            {
                return dot(color, float3(0.2126, 0.7152, 0.0722));
            }

            float3 Aces(float3 color)
            {
                return saturate((color * (2.51 * color + 0.03)) / (color * (2.43 * color + 0.59) + 0.14));
            }

            float3 GradeSplitTone(float3 color)
            {
                float luma = saturate(Luma(color));
                float3 warm = float3(1.0, 0.77, 0.48);
                float3 cool = float3(0.62, 0.76, 1.0);
                color = lerp(color, color * cool, (1.0 - luma) * _CoolShadows);
                color = lerp(color, color * warm, smoothstep(0.45, 1.0, luma) * _WarmHighlights);
                return color;
            }

            #ifdef WOLF_ATRIUM
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4 _Atrium; // world-space emitter, distance to floor
            float4x4 _ViewToWorld;
            float2 _Frustum;
            float _HallBlend;

            float EyeDepth(float2 uv)
            {
                return LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, uv));
            }

            // Opposite samples cancel the first-order gradient on flat surfaces.
            // Reject distant discontinuities so the foreground rail doesn't halo.
            float Contact(float2 uv, float2 offset, float z)
            {
                float2 d = z - float2(EyeDepth(uv + offset), EyeDepth(uv - offset));
                float fade = saturate(1.0 - max(abs(d.x), abs(d.y)) * 1.65);
                return saturate((d.x + d.y - 0.008) * 6.0) * fade;
            }

            float3 HallLight(float2 uv, float3 scene)
            {
                float2 ndc = uv * 2.0 - 1.0;
                float3 ray = mul((float3x3)_ViewToWorld, float3(ndc * _Frustum, -1.0));
                float z = EyeDepth(uv);
                float2 r = 0.095 / (max(2.0, z) * _Frustum);
                float ao = Contact(uv, float2(r.x, 0), z) + Contact(uv, float2(0, r.y), z)
                         + Contact(uv, r * 0.39, z) + Contact(uv, r * float2(-0.39, 0.39), z);
                float3 base = scene * float3(0.68, 0.74, 0.88) * (1.0 - ao * 0.12);

                // Bound the integration to the light volume and the first visible surface.
                float3 origin = _ViewToWorld._m03_m13_m23 - _Atrium.xyz;
                float3 mid = origin + float3(0, _Atrium.w * 0.44, 0);
                float len = length(ray);
                ray /= len;
                float nearest = -dot(mid, ray);
                float span = sqrt(max(0.0, nearest * nearest - dot(mid, mid) + _Atrium.w * _Atrium.w * 0.55));
                float start = max(0.0, nearest - span);
                float end = min(z * len, nearest + span);
                float scatter = 0.0;
                if (end > start)
                {
                    float stepLength = (end - start) / 16.0;
                    [unroll] for (int j = 0; j < 16; ++j)
                    {
                        float3 p = origin + ray * (start + (j + 0.5) * stepLength);
                        float h = max(0.0, -p.y);
                        p.xz -= float2(-0.22, 0.12) * h;
                        float radius = 0.85 + h * 0.35;
                        float falloff = exp2(-1.6 * dot(p.xz, p.xz) / (radius * radius));
                        scatter += falloff * saturate(1.0 - p.y * 1.5) / (1.0 + h * h * 0.26);
                    }
                    scatter *= stepLength;
                }
                return lerp(scene, base + float3(0.30, 0.158, 0.049) * scatter, _HallBlend);
            }
            #endif

            float4 frag_composite(v2f i) : SV_Target
            {
                float2 uv = i.uv;
                float3 color = max(tex2D(_MainTex, uv).rgb, 0.0);

                float2 localStep = _MainTex_TexelSize.xy * _LocalRadius;
                float3 localAverage = color * 0.36;
                localAverage += tex2D(_MainTex, uv + float2(localStep.x, 0.0)).rgb * 0.16;
                localAverage += tex2D(_MainTex, uv - float2(localStep.x, 0.0)).rgb * 0.16;
                localAverage += tex2D(_MainTex, uv + float2(0.0, localStep.y)).rgb * 0.16;
                localAverage += tex2D(_MainTex, uv - float2(0.0, localStep.y)).rgb * 0.16;
                #ifdef WOLF_ATRIUM
                // Narrow HDR glints on rails must not imprint dark copies on
                // the surrounding floor when applying the sharpening filter.
                float3 detail = color - localAverage;
                color += lerp(detail, clamp(detail, -0.035, 0.1), _HallBlend) * _LocalContrast;
                color = HallLight(uv, max(color, 0.0));
                #else
                color += (color - localAverage) * _LocalContrast;
                #endif

                color += tex2D(_BloomTex, uv).rgb * _BloomIntensity;
                color = GradeSplitTone(color * _Exposure);
                color = Aces(color);

                // Raise polished-stone and lamp highlights without washing the
                // room midtones. This supplies the bright shoulder visible in
                // the reference while ACES still protects emissive bulbs.
                float highlightLuma = Luma(color);
                float highlightMask = smoothstep(0.34, 0.82, highlightLuma);
                color += color * (1.0 - color) * (_HighlightPunch * highlightMask);

                float liftLuma = Luma(color);
                float liftMask = (1.0 - smoothstep(0.22, 0.78, liftLuma)) * smoothstep(0.004, 0.05, liftLuma);
                color += (1.0 - color) * (_ShadowLift * liftMask);

                color = max(color - _BlackPoint, 0.0) / max(1.0 - _BlackPoint, 0.0001);
                color = (color - 0.5) * _Contrast + 0.5;

                float luma = Luma(color);
                color = lerp(float3(luma, luma, luma), color, _Saturation);

                float2 centered = uv * 2.0 - 1.0;
                float vignette = 1.0 - dot(centered, centered) * _Vignette;
                color *= saturate(vignette);

                return float4(saturate(color), 1.0);
            }
            ENDCG
        }
    }

    Fallback Off
}
