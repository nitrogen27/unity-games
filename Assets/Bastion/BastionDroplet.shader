// Blood in flight: small, wet and dark.
Shader "WolfMini/Bastion/Blood Drop"
{
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        CGPROGRAM
        #pragma target 3.0
        #pragma surface surf Standard finalgbuffer:PackDrop
        #pragma multi_compile _ TWO_ROOMS_LINEAR

        #if defined(UNITY_PASS_DEFERRED) && defined(TWO_ROOMS_LINEAR) && defined(UNITY_COLORSPACE_GAMMA)
            #define DROP_PACK_LINEAR
        #endif

        struct Input { float3 worldPos; };

        void surf(Input i, inout SurfaceOutputStandard o)
        {
            half3 c = half3(.085, .0022, .0016);
            #if defined(UNITY_COLORSPACE_GAMMA) && !defined(DROP_PACK_LINEAR)
                c = LinearToGammaSpace(c);
            #endif
            o.Albedo = c;
            o.Metallic = 0;
            o.Smoothness = .8;
            o.Occlusion = 1;
            o.Alpha = 1;
        }

        // The same packing as the Field Kit.
        void PackDrop(Input i, SurfaceOutputStandard s, inout half4 diffuse,
                      inout half4 spec, inout half4 normal, inout half4 emission)
        {
            #if defined(DROP_PACK_LINEAR)
                diffuse.rgb = unity_ColorSpaceDielectricSpec.a * LinearToGammaSpace(s.Albedo);
                spec.rgb = LinearToGammaSpace(half3(.04, .04, .04));
            #endif
        }
        ENDCG
    }
    FallBack Off
}
