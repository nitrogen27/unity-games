Shader "WolfMini/Bastion/Field Kit"
{
    Properties
    {
        [NoScaleOffset] _MainTex ("Albedo", 2D) = "white" {}
        [NoScaleOffset] _MetallicGlossMap ("Metallic (R) / smoothness (A)", 2D) = "black" {}
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        CGPROGRAM
        #pragma target 3.0
        #pragma surface surf Standard fullforwardshadows addshadow vertex:vert finalgbuffer:PackFieldKit
        #pragma multi_compile _ TWO_ROOMS_LINEAR

        sampler2D _MainTex, _MetallicGlossMap;

        #if defined(UNITY_PASS_DEFERRED) && defined(TWO_ROOMS_LINEAR) && defined(UNITY_COLORSPACE_GAMMA)
            #define FIELD_KIT_PACK_LINEAR
        #endif

        float4 _WoundA, _WoundB;

        struct Input
        {
            float2 atlas;
            float3 worldPos;
            half4 finish;
        };

        // FieldKit_RGB and FieldKit_MS share 8 x 4 tiles, numbered from bottom left.
        // Each triangle stays in one tile, so select its finish per vertex.
        // x: linear albedo gain, y: saturation, z: metallic scale, w: smoothness offset.
        half4 Finish(int tile)
        {
            if (tile <= 2 || tile == 20) return half4(1.70, 1, 0, .04);    // wool, blanket
            if (tile == 4) return half4(1.15, 1, 1.75, .04);              // brass
            if (tile == 5) return half4(1.55, .90, 1, -.10);              // oxidized iron
            if (tile == 6) return half4(1.27, .90, 1.70, .03);           // bare steel
            if (tile == 11) return half4(1.80, 1, 0, -.12);               // mask rubber
            if (tile == 12 || tile == 13) return half4(1.08, 1, 0, 0);    // lenses
            if (tile == 14) return half4(1.12, 1, .80, -.04);             // helmet and gun casing
            if (tile == 17 || tile == 18) return half4(.94, .60, 0, .11); // wood
            if (tile == 21) return half4(1, .95, 0, -.21);                // painted cross
            if (tile == 22) return half4(1.95, .88, 0, -.16);             // ammunition tin
            if (tile == 7 || tile == 16 || tile == 19)
                return half4(1, 1, 0, .03);                              // insignia, canvas
            return half4(1.75, .92, 0, 0);                               // leather, straps
        }

        void vert(inout appdata_full v, out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input, o);
            o.atlas = v.texcoord.xy;
            int2 cell = (int2)floor(o.atlas * float2(8, 4));
            o.finish = Finish(cell.x + 8 * cell.y);
        }

        // Object-space marks follow the joint, including the IK stretch.
        void Stain(float3 p, float4 wound, inout half3 colour, inout half2 ms)
        {
            if (wound.w == 0) return;
            float3 v = (p - wound.xyz) / max(.001, wound.w);
            float d = length(v);
            if (d > 1.35) return;
            float3 grain = sin(v.zxy * 19 + cos(v.xyz * 11) * 2);
            float edge = d + .115 * dot(grain, float3(1,.73,.68));
            half wet = 1 - smoothstep(.49, 1.04, edge);
            half3 red = half3(.136,.0014,.001) * (.66 + .19 * grain.x + .15 * grain.z);
            red *= .18 + .82 * smoothstep(.095, .23, d);
            colour = lerp(colour, red, wet);
            ms = lerp(ms, half2(0, .41), wet);
        }

        void surf(Input i, inout SurfaceOutputStandard o)
        {
            half3 c = tex2D(_MainTex, i.atlas).rgb;
            half2 ms = tex2D(_MetallicGlossMap, i.atlas).ra;
            #if defined(UNITY_COLORSPACE_GAMMA)
                c = GammaToLinearSpace(c);
            #endif
            half grey = dot(c, half3(.2126, .7152, .0722));
            c = min(.92, lerp(grey, c, i.finish.y) * i.finish.x);
            if (_WoundA.w < 0)
            {
                c = half3(.095, .0011, .0008);
                ms = half2(0, .47);
            }
            else if (_WoundA.w > 0)
            {
                float3 localPoint = mul(unity_WorldToObject, float4(i.worldPos, 1)).xyz;
                Stain(localPoint, _WoundA, c, ms);
                Stain(localPoint, _WoundB, c, ms);
            }
            #if defined(UNITY_COLORSPACE_GAMMA) && !defined(FIELD_KIT_PACK_LINEAR)
                c = LinearToGammaSpace(c);
            #endif
            o.Albedo = c;
            o.Metallic = saturate(ms.x * i.finish.z);
            o.Smoothness = saturate(ms.y + i.finish.w);
            o.Occlusion = 1;
            o.Alpha = 1;
        }

        // TwoRoomsDeferred and TwoRoomsLightScattering decode the diffuse buffer
        // after dividing by the gamma dielectric factor. Split the metal in linear
        // space before packing both buffers. Leave Unity's other cameras alone.
        void PackFieldKit(Input i, SurfaceOutputStandard s, inout half4 diffuse,
                          inout half4 spec, inout half4 normal, inout half4 emission)
        {
            #if defined(FIELD_KIT_PACK_LINEAR)
                diffuse.rgb = unity_ColorSpaceDielectricSpec.a * LinearToGammaSpace(s.Albedo * (1 - s.Metallic));
                spec.rgb = LinearToGammaSpace(lerp(half3(.04, .04, .04), s.Albedo, s.Metallic));
            #endif
        }
        ENDCG
    }
    FallBack "Standard"
}
