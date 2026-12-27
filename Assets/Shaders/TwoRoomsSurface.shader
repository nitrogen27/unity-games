Shader "WolfMini/Two Rooms Surface"
{
    Properties
    {
        [NoScaleOffset] _MainTex ("Albedo", 2D) = "white" {}
        [NoScaleOffset] [Normal] _BumpMap ("Tangent normal", 2D) = "bump" {}
        [NoScaleOffset] _MAHS ("Metallic / Occlusion / Height / Smoothness", 2D) = "white" {}
        _TileMeters ("Tile width (m)", Float) = 3.6
        _Origin ("UV phase (tiles)", Vector) = (0,0,0,0)
        _Polish ("Stone polish", Range(0,1)) = 0
        _Relief ("Relief range (m)", Range(0,0.06)) = 0.042
        _Reflectance ("Reflectance gain", Range(0.5,3)) = 1
        _Saturation ("Saturation", Range(0,1)) = 1
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        CGPROGRAM
        #pragma target 3.0
        #pragma surface surf Standard fullforwardshadows vertex:vert addshadow

        sampler2D _MainTex, _BumpMap, _MAHS;
        float _TileMeters, _Relief, _Polish, _Reflectance, _Saturation;
        float4 _Origin, _BumpMap_TexelSize;

        struct Input
        {
            float2 tileUV;
            float3 viewDir;
        };

        // Flat, axis-aligned room faces. One projection per face keeps
        // adjacent blocks in phase without sampling three sets of maps.
        void vert(inout appdata_full v, out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input, o);
            float3 p = mul(unity_ObjectToWorld, v.vertex).xyz;
            float3 n = UnityObjectToWorldNormal(v.normal);
            float3 t = abs(n.y) > 0.5 ? float3(1,0,0) : normalize(cross(n, float3(0,1,0)));
            float3 b = cross(t, n);
            v.tangent = float4(normalize(mul((float3x3)unity_WorldToObject, t)), -unity_WorldTransformParams.w);
            o.tileUV = float2(dot(p, t), dot(p, b)) / max(_TileMeters, 0.001) + _Origin.xy;
        }

        // Both act on linear reflectance, so its area mean scales exactly. The
        // mean is a constant of the light transfer (TwoRoomsLightScattering).
        half3 Tone(half3 c)
        {
            if (_Reflectance == 1 && _Saturation == 1) return c;
            #ifdef UNITY_COLORSPACE_GAMMA
                c = GammaToLinearSpace(c);
            #endif
            c = min(.9, lerp(dot(c, half3(.2126,.7152,.0722)), c, _Saturation) * _Reflectance);
            #ifdef UNITY_COLORSPACE_GAMMA
                c = LinearToGammaSpace(c);
            #endif
            return c;
        }

        void surf(Input i, inout SurfaceOutputStandard o)
        {
            float2 uv = i.tileUV;
            half height = tex2D(_MAHS, uv).b;
            uv += ParallaxOffset(height, _Relief / max(_TileMeters, 0.001), i.viewDir);
            half4 mask = tex2D(_MAHS, uv);
            o.Albedo = Tone(tex2D(_MainTex, uv).rgb);
            o.Normal = UnpackNormal(tex2D(_BumpMap, uv));
            o.Metallic = mask.r;
            o.Occlusion = mask.g;
            // The high points of the slabs wear smooth, the grout stays porous.
            half wear = _Polish * smoothstep(.16, .5, mask.b) * mask.g;
            o.Smoothness = mask.a;
            if (_Polish > 0)
            {
                // A tighter sample of the same stone gives the specular
                // reflection fine variation without repeating the grout.
                float2 phase = mul(float2x2(5.3,-2.1,3.8,8.7), uv);
                // Fold only the interior of a single stone. The original
                // mapping remains the sole source of slab boundaries.
                float2 microUV = float2(.092,.478) + float2(.158,.104)*abs(frac(phase)*2-1);
                half3 micro = UnpackNormal(tex2D(_BumpMap, microUV));
                half4 pore = tex2D(_MAHS,microUV);
                half2 gradient = clamp(micro.xy*2.7, -.085, .085);
                o.Normal = normalize(half3(o.Normal.xy * (1+wear) + gradient*wear, o.Normal.z));
                half sheen = .73 + (pore.a - .45)*.55 + (mask.a - .4)*.64;
                o.Smoothness = lerp(mask.a,clamp(sheen,.38,.84),wear);
                // Relief finer than a pixel averages out in the mip levels, and
                // distant slabs would shine as if wet. Its slopes return as
                // roughness: what Floor_Limestone_Normal loses over the texels
                // of a pixel, fitted to frames with 64 samples per pixel, and
                // the jumps between pixels that break bright seams into dashes.
                float2 across = ddx(i.tileUV)*_BumpMap_TexelSize.zw, along = ddy(i.tileUV)*_BumpMap_TexelSize.zw;
                float texels = .106*pow(abs(across.x*along.y-across.y*along.x),1.15);
                float lost = texels/(1+texels);
                float3 dx = ddx(o.Normal), dy = ddy(o.Normal);
                float slopes = lost * (.00066*(1+wear)*(1+wear) + .0014*wear*wear
                    + .25*lost*(dot(dx,dx)+dot(dy,dy)));
                float rough = 1-o.Smoothness;
                rough *= rough;
                o.Smoothness = 1-sqrt(sqrt(rough*rough + 2*slopes));
            }
            o.Alpha = 1;
        }
        ENDCG
    }
    FallBack "Diffuse"
}
