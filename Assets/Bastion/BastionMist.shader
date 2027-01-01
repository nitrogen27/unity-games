// The finest of the spray, too small to draw a drop at a time: a ragged cloud
// on a card turned to the eye. It is written into the deferred buffers as a
// stipple that changes every frame, which the temporal filter averages into a
// haze, so the room's own lamps light it and nothing here glows.
Shader "WolfMini/Bastion/Blood Mist"
{
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Cull Off
        CGPROGRAM
        #pragma target 3.0
        #pragma surface surf Standard vertex:Vert finalgbuffer:PackMist
        #pragma multi_compile _ TWO_ROOMS_LINEAR
        #include "BastionNoise.cginc"

        #if defined(UNITY_PASS_DEFERRED) && defined(TWO_ROOMS_LINEAR) && defined(UNITY_COLORSPACE_GAMMA)
            #define MIST_PACK_LINEAR
        #endif

        // puff: how much of the cloud is left, and a number to tell it apart.
        struct Input { float3 worldPos; float4 screenPos; float2 corner; float2 puff; };

        // The card has no depth, so the length of its third axis carries how
        // much is left of it.
        void Vert(inout appdata_full v, out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input, o);
            float3 wide = float3(unity_ObjectToWorld._m00, unity_ObjectToWorld._m10, unity_ObjectToWorld._m20);
            float3 tall = float3(unity_ObjectToWorld._m01, unity_ObjectToWorld._m11, unity_ObjectToWorld._m21);
            float3 deep = float3(unity_ObjectToWorld._m02, unity_ObjectToWorld._m12, unity_ObjectToWorld._m22);
            o.corner = v.texcoord.xy * 2 - 1;
            o.puff = float2(length(deep), frac(length(tall) / max(length(wide), 1e-5) * 13.7));
        }

        void surf(Input i, inout SurfaceOutputStandard o)
        {
            float3 at = float3(i.corner * 3.2, i.puff.y * 19);
            float cloud = BastionNoise(at) * .6 + BastionNoise(at * 3.3) * .4;
            float density = saturate(1 - dot(i.corner, i.corner)) * saturate(cloud * 3 - 1.15) * i.puff.x;
            float2 pixel = floor(i.screenPos.xy / i.screenPos.w * _ScreenParams.xy) + 5.588238 * fmod(floor(_Time.y * 60), 64);
            clip(density * .45 - frac(52.9829189 * frac(dot(pixel, float2(.06711056, .00583715)))) - .002);

            half3 c = half3(.12, .0032, .0024);
            #if defined(UNITY_COLORSPACE_GAMMA) && !defined(MIST_PACK_LINEAR)
                c = LinearToGammaSpace(c);
            #endif
            o.Albedo = c;
            o.Metallic = 0;
            o.Smoothness = .35;
            o.Occlusion = 1;
            o.Alpha = 1;
        }

        // The same packing as the Field Kit. A cloud has no face, so it is lit
        // as if turned half to the eye and half to the lamps above.
        void PackMist(Input i, SurfaceOutputStandard s, inout half4 diffuse,
                      inout half4 spec, inout half4 normal, inout half4 emission)
        {
            normal.rgb = normalize(normalize(_WorldSpaceCameraPos - i.worldPos) + float3(0, .8, 0)) * .5 + .5;
            #if defined(MIST_PACK_LINEAR)
                diffuse.rgb = unity_ColorSpaceDielectricSpec.a * LinearToGammaSpace(s.Albedo);
                spec.rgb = LinearToGammaSpace(half3(.04, .04, .04));
            #endif
        }
        ENDCG
    }
    FallBack Off
}
