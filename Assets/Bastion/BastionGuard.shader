Shader "WolfMini/Bastion/Guard"
{
    Properties
    {
        [NoScaleOffset] _MainTex ("Albedo", 2D) = "white" {}
        [NoScaleOffset] _BumpMap ("Relief", 2D) = "bump" {}
        [NoScaleOffset] _MetallicGlossMap ("Metal (R) occlusion (G) cloth or leather (B) smoothness (A)", 2D) = "black" {}
        [NoScaleOffset] _Weave ("Weave: slope (RG) shade (A)", 2D) = "gray" {}
        [NoScaleOffset] _Grain ("Grain: slope (RG) shade (A)", 2D) = "gray" {}
        _DetailScale ("Detail tiling", Float) = 52
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        CGPROGRAM
        #pragma target 3.0
        #pragma surface surf Standard fullforwardshadows addshadow vertex:vert finalgbuffer:PackGuard
        #pragma multi_compile _ TWO_ROOMS_LINEAR

        #include "BastionNoise.cginc"

        sampler2D _MainTex, _BumpMap, _MetallicGlossMap, _Weave, _Grain;
        float _DetailScale;

        #if defined(UNITY_PASS_DEFERRED) && defined(TWO_ROOMS_LINEAR) && defined(UNITY_COLORSPACE_GAMMA)
            #define GUARD_PACK_LINEAR
        #endif

        // Object-space point and radius of up to four wounds, and (in x) when
        // each of them opened.
        float4 _Wounds[4], _Opened[4];

        struct Input
        {
            float2 atlas;
            float3 rest;
            float3 down;
        };

        void vert(inout appdata_full v, out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input, o);
            o.atlas = v.texcoord.xy;
            o.rest = v.vertex.xyz;
            o.down = mul((float3x3)unity_WorldToObject, float3(0, -1, 0));
        }

        // How the clothing takes a bullet: a dark torn hole, a soaked patch
        // that goes on spreading, mostly downward, and runs from its lower edge.
        // The marks are in object space, so they follow the joint.
        void Wound(float3 p, float3 down, float4 wound, float born,
                   inout half3 colour, inout half metal, inout half smooth, inout half3 bump)
        {
            if (wound.w <= 0) return;
            float3 v = (p - wound.xyz) / wound.w;
            float below = dot(v, down);
            float3 side = v - below * down;
            float across = length(side);
            if (across > 2.6 || below < -2 || below > 7) return;

            float age = max(0, _Time.y - born);
            float grown = 1 - exp(-age * .22);
            float d = length(float2(across, below > 0 ? below / (1 + 1.3 * grown) : below));
            float ragged = BastionNoise(p * 48) - .5 + .55 * (BastionNoise(p * 130) - .5);
            float reach = .52 + .62 * grown;
            float soaked = 1 - smoothstep(reach - .12, reach + .1, d + ragged * .75);
            float fringe = (1 - smoothstep(reach, reach + .45, d + ragged * .9)) * (1 - soaked);

            float lane = BastionNoise(float3(side.x * 7, born, side.z * 7));
            float run = below > 0 ? (1 - smoothstep(grown * 4.5, grown * 5.5 + .6, below)) * smoothstep(.56, .68, lane)
                * (1 - smoothstep(.25, .6, across)) * grown : 0;
            float wet = saturate(max(soaked, run * 1.6));
            float dried = smoothstep(14, 55, age);

            half3 blood = lerp(half3(.052, .0016, .0011), half3(.022, .0022, .0014), dried);
            colour = lerp(colour, colour * half3(.34, .075, .055) + blood * .7, fringe * .7);
            colour = lerp(colour, colour * half3(.2, .012, .01) + blood, wet);
            metal *= 1 - wet;
            smooth = lerp(smooth, lerp(.66, .3, dried), wet * .95);
            bump = lerp(bump, half3(0, 0, 1), wet * .5);

            float hole = 1 - smoothstep(.12, .19, d + ragged * .14);
            float torn = (1 - smoothstep(.2, .34, d + ragged * .3)) * (1 - hole);
            colour = lerp(colour, half3(.10, .012, .008), torn * .75);
            colour = lerp(colour, half3(.0045, .0002, .0002), hole);
            smooth = lerp(smooth, .78, hole);
        }

        void surf(Input i, inout SurfaceOutputStandard o)
        {
            half3 c = tex2D(_MainTex, i.atlas).rgb;
            half4 mask = tex2D(_MetallicGlossMap, i.atlas);
            half3 bump = UnpackNormal(tex2D(_BumpMap, i.atlas));
            #if defined(UNITY_COLORSPACE_GAMMA)
                c = GammaToLinearSpace(c);
            #endif

            // Threads and grain too fine for the atlas.
            half cloth = saturate((mask.b - .75) * 4), hide = saturate(1 - abs(mask.b - .5) * 4);
            half4 weave = tex2D(_Weave, i.atlas * _DetailScale);
            half4 grain = tex2D(_Grain, i.atlas * _DetailScale);
            c *= 1 + (weave.a - .5) * cloth * .3 + (grain.a - .5) * hide * .28;
            bump.xy += (weave.rg * 2 - 1) * (cloth * .36) + (grain.rg * 2 - 1) * (hide * .34);
            bump = normalize(bump);

            half metal = mask.r, smooth = mask.a;
            float3 down = normalize(i.down);
            for (int w = 0; w < 4; ++w)
                Wound(i.rest, down, _Wounds[w], _Opened[w].x, c, metal, smooth, bump);

            #if defined(UNITY_COLORSPACE_GAMMA) && !defined(GUARD_PACK_LINEAR)
                c = LinearToGammaSpace(c);
            #endif
            o.Albedo = c;
            o.Normal = bump;
            o.Metallic = metal;
            o.Smoothness = smooth;
            o.Occlusion = mask.g;
            o.Alpha = 1;
        }

        // The same packing as the Field Kit: TwoRoomsDeferred and
        // TwoRoomsLightScattering decode the diffuse buffer after dividing by
        // the gamma dielectric factor.
        void PackGuard(Input i, SurfaceOutputStandard s, inout half4 diffuse,
                       inout half4 spec, inout half4 normal, inout half4 emission)
        {
            #if defined(GUARD_PACK_LINEAR)
                diffuse.rgb = unity_ColorSpaceDielectricSpec.a * LinearToGammaSpace(s.Albedo * (1 - s.Metallic));
                spec.rgb = LinearToGammaSpace(lerp(half3(.04, .04, .04), s.Albedo, s.Metallic));
            #endif
        }
        ENDCG
    }
    FallBack "Standard"
}
