Shader "WolfMini/Two Rooms Surface"
{
    Properties
    {
        [NoScaleOffset] _BaseMap ("Albedo", 2D) = "white" {}
        [NoScaleOffset] [Normal] _BumpMap ("Tangent normal", 2D) = "bump" {}
        [NoScaleOffset] _MAHS ("Metallic / Occlusion / Height / Smoothness", 2D) = "white" {}
        _TileMeters ("Tile width (m)", Float) = 3.6
        _Origin ("UV phase (tiles)", Vector) = (0,0,0,0)
        _Polish ("Stone polish", Range(0,1)) = 0
        _Relief ("Relief range (m)", Range(0,0.06)) = 0.042
        _Reflectance ("Reflectance gain", Range(0.5,3)) = 1
        _Saturation ("Saturation", Range(0,1)) = 1
        [HideInInspector] _BaseColor ("GI reflectance", Color) = (1,1,1,1)
        [HideInInspector] _Cull ("Cull", Float) = 2
        [HideInInspector] _ZWrite ("Depth write", Float) = 1
        [HideInInspector] _Smoothness ("Smoothness", Float) = 0.3
        [HideInInspector] _Metallic ("Metallic", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" }
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #include_with_pragmas "Assets/Shaders/TwoRoomsForward.hlsl"

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
            TEXTURE2D(_BumpMap); SAMPLER(sampler_BumpMap);
            TEXTURE2D(_MAHS); SAMPLER(sampler_MAHS);
            float4 _BumpMap_TexelSize;
            CBUFFER_START(UnityPerMaterial)
                float4 _Origin;
                float _TileMeters, _Relief, _Polish, _Reflectance, _Saturation;
            CBUFFER_END

            half3 Tone(half3 c)
            {
                half luma = dot(c, half3(.2126, .7152, .0722));
                return min(.9, lerp(luma, c, _Saturation) * _Reflectance);
            }

            void RoomMaterial(RoomVaryings i, float3 viewWS, inout SurfaceData o, inout float3 normalWS)
            {
                // Preserve the world-space phase across adjacent blocks.
                float3 t = abs(normalWS.y) > .5 ? float3(1,0,0) : normalize(cross(normalWS, float3(0,1,0)));
                float3 b = cross(t, normalWS);
                float2 tileUV = float2(dot(i.positionWS, t), dot(i.positionWS, b)) / max(_TileMeters, .001) + _Origin.xy;
                float3 v = mul(float3x3(t, b, normalWS), viewWS);
                float2 uv = tileUV;
                half height = SAMPLE_TEXTURE2D(_MAHS, sampler_MAHS, uv).b;
                uv += (height - .5) * _Relief / max(_TileMeters, .001) * v.xy / (v.z + .42);
                half4 mask = SAMPLE_TEXTURE2D(_MAHS, sampler_MAHS, uv);
                o.albedo = Tone(SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv).rgb);
                o.normalTS = UnpackNormal(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, uv));
                o.metallic = mask.r;
                o.occlusion = mask.g;
                // The high points of the slabs wear smooth, the grout stays porous.
                half wear = _Polish * smoothstep(.16, .5, mask.b) * mask.g;
                o.smoothness = mask.a;
                if (_Polish > 0)
                {
                    // A tighter sample of the same stone gives the specular
                    // reflection fine variation without repeating the grout.
                    float2 phase = mul(float2x2(5.3,-2.1,3.8,8.7), uv);
                    // Fold only the interior of a single stone. The original
                    // mapping remains the sole source of slab boundaries.
                    float2 microUV = float2(.092,.478) + float2(.158,.104)*abs(frac(phase)*2-1);
                    half3 micro = UnpackNormal(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, microUV));
                    half4 pore = SAMPLE_TEXTURE2D(_MAHS, sampler_MAHS, microUV);
                    half2 gradient = clamp(micro.xy*2.7, -.085, .085);
                    o.normalTS = normalize(half3(o.normalTS.xy * (1+wear) + gradient*wear, o.normalTS.z));
                    half sheen = .73 + (pore.a - .45)*.55 + (mask.a - .4)*.64;
                    o.smoothness = lerp(mask.a,clamp(sheen,.38,.84),wear);
                    // Relief finer than a pixel averages out in the mip levels, and
                    // distant slabs would shine as if wet. Its slopes return as
                    // roughness: what Floor_Limestone_Normal loses over the texels
                    // of a pixel, fitted to frames with 64 samples per pixel, and
                    // the jumps between pixels that break bright seams into dashes.
                    float2 across = ddx(tileUV)*_BumpMap_TexelSize.zw, along = ddy(tileUV)*_BumpMap_TexelSize.zw;
                    float texels = .106*pow(abs(across.x*along.y-across.y*along.x),1.15);
                    float lost = texels/(1+texels);
                    float3 dx = ddx(o.normalTS), dy = ddy(o.normalTS);
                    float slopes = lost * (.00066*(1+wear)*(1+wear) + .0014*wear*wear
                        + .25*lost*(dot(dx,dx)+dot(dy,dy)));
                    float rough = 1-o.smoothness;
                    rough *= rough;
                    o.smoothness = 1-sqrt(sqrt(rough*rough + 2*slopes));
                }
                normalWS = normalize(mul(o.normalTS, float3x3(t, b, normalWS)));
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
        UsePass "Universal Render Pipeline/Lit/DepthOnly"
        UsePass "Universal Render Pipeline/Lit/DepthNormals"
        UsePass "Universal Render Pipeline/Lit/MotionVectors"
        UsePass "Universal Render Pipeline/Lit/Meta"
    }
}
