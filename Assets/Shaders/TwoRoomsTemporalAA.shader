Shader "Hidden/Wolf/Two Rooms Temporal AA"
{
    Properties
    {
        _MainTex ("Current frame", 2D) = "white" {}
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        Pass
        {
            Name "Temporal resolve"
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment Resolve
            #include "UnityCG.cginc"

            sampler2D _MainTex, _HistoryTex, _CameraMotionVectorsTexture;
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4 _MainTex_TexelSize;
            float2 _SampleOffset;
            float _HistoryWeight;

            float3 ToYCoCg(float3 rgb)
            {
                return float3(dot(rgb, float3(0.25, 0.5, 0.25)),
                              (rgb.r - rgb.b) * 0.5, (2 * rgb.g - rgb.r - rgb.b) * 0.25);
            }

            float3 ToRGB(float3 c)
            {
                return float3(c.x + c.y - c.z, c.x + c.z, c.x - c.y - c.z);
            }

            float4 Resolve(v2f_img i) : SV_Target
            {
                float2 uv = i.uv;
                float2 pixel = abs(_MainTex_TexelSize.xy);
                float2 motionUV = uv;
                float2 offset = _SampleOffset;
                #if UNITY_UV_STARTS_AT_TOP
                    offset.y = -offset.y;
                    if (_MainTex_TexelSize.y < 0) motionUV.y = 1 - motionUV.y;
                #endif

                float depth = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, motionUV));
                float2 velocity = tex2D(_CameraMotionVectorsTexture, motionUV).xy;
                #if UNITY_UV_STARTS_AT_TOP
                    if (_MainTex_TexelSize.y < 0) velocity.y = -velocity.y;
                #endif
                float2 prevUV = uv - velocity;
                float speed = length(velocity * _MainTex_TexelSize.zw);
                float moving = saturate(speed * 0.6);
                float3 lo = 1e9, hi = -1e9;
                float3 center = 0;
                // Keep history inside the colours actually visible in this 3x3 neighbourhood.
                [unroll] for (int y = -1; y <= 1; y++)
                [unroll] for (int x = -1; x <= 1; x++)
                {
                    float3 rgb = tex2D(_MainTex, uv + float2(x, y) * pixel).rgb;
                    float3 c = ToYCoCg(rgb);
                    lo = min(lo, c);
                    hi = max(hi, c);
                    if (x == 0 && y == 0) center = rgb;
                }

                float4 history = tex2D(_HistoryTex, prevUV);
                float3 old = ToYCoCg(history.rgb);
                float3 mid = (lo + hi) * 0.5;
                float3 extent = (hi - lo) * 0.5 + 0.0005;
                float3 delta = abs(old - mid) / extent;
                float scale = max(1.0, max(delta.x, max(delta.y, delta.z)));
                old = mid + (old - mid) / scale;

                // Reject disocclusions. Static silhouette pixels must retain subpixel coverage.
                // The depth sign flags a moving surface, including a door that just left this pixel.
                float depthError = abs(abs(history.a) - depth) / max(depth, 0.05);
                float reject = smoothstep(0.025, 0.10, depthError) * max(moving, history.a < 0 ? 1.0 : 0.0);
                float weight = lerp(_HistoryWeight, min(_HistoryWeight, 0.68), moving);
                weight *= (1 - reject) * (1 - 0.55 * saturate(speed / 64));
                if (any(prevUV < 0) || any(prevUV > 1)) weight = 0;

                float3 stable = tex2D(_MainTex, uv - offset * pixel).rgb;
                float3 current = lerp(center, stable, moving);
                return float4(lerp(current, ToRGB(old), weight), speed > 0.5 ? -depth : depth);
            }
            ENDCG
        }

        Pass
        {
            Name "Present"
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment Present
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            half4 Present(v2f_img i) : SV_Target
            {
                return half4(tex2D(_MainTex, i.uv).rgb, 1);
            }
            ENDCG
        }
    }
    Fallback Off
}
