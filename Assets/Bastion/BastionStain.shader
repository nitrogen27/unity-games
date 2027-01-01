// Blood left on the building, written over the deferred buffers where it lies,
// so the lamps, their shadows and the indirect light treat it as a surface.
Shader "WolfMini/Bastion/Blood Stain"
{
    Properties
    {
        [NoScaleOffset] _MainTex ("Spatter and drops, thickness in red", 2D) = "black" {}
    }
    SubShader
    {
        Tags { "Queue"="Geometry+20" "RenderType"="Opaque" "ForceNoShadowCasting"="True" "IgnoreProjector"="True" }
        Pass
        {
            Tags { "LightMode"="Deferred" }
            ZWrite Off
            ZTest LEqual
            Offset -1, -1
            // Colour and normal are laid over by coverage; occlusion stays; the
            // wet surface only ever makes what it lies on smoother.
            Blend 0 SrcAlpha OneMinusSrcAlpha, Zero One
            Blend 1 SrcAlpha OneMinusSrcAlpha, One One
            BlendOp 1 Add, Max
            Blend 2 SrcAlpha OneMinusSrcAlpha, Zero One
            ColorMask 0 3

            CGPROGRAM
            #pragma target 4.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            #include "BastionNoise.cginc"

            sampler2D _MainTex;
            // x: 0 from the sheet, 1 a pool, 2 a run. y: when it landed.
            // z: tile of the sheet, or a seed. w: strength.
            float4 _Stain;

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 world : TEXCOORD1;
                float3 normal : TEXCOORD2;
                float3 side : TEXCOORD3;
                float3 along : TEXCOORD4;
                float2 span : TEXCOORD5;
            };

            v2f vert(appdata_base v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord.xy;
                o.world = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.normal = UnityObjectToWorldNormal(v.normal);
                float3 side = mul((float3x3)unity_ObjectToWorld, float3(1, 0, 0));
                float3 along = mul((float3x3)unity_ObjectToWorld, float3(0, 0, 1));
                o.span = float2(length(side), length(along));
                o.side = side / max(1e-5, o.span.x);
                o.along = along / max(1e-5, o.span.y);
                return o;
            }

            struct Buffers
            {
                half4 diffuse : SV_Target0;
                half4 spec : SV_Target1;
                half4 normal : SV_Target2;
                half4 emission : SV_Target3;
            };

            Buffers frag(v2f i)
            {
                float age = max(0, _Time.y - _Stain.y);
                float cover = 0, thick = 0;
                float2 lean = 0;
                if (_Stain.x < .5)
                {
                    float tile = floor(_Stain.z + .5);
                    float2 uv = (i.uv + float2(fmod(tile, 4), floor(tile / 4))) * float2(.25, .5);
                    // The sheet's own derivatives: the tile offset is constant.
                    thick = tex2Dgrad(_MainTex, uv, ddx(i.uv * float2(.25, .5)), ddy(i.uv * float2(.25, .5))).r;
                    cover = saturate(thick * 1.7);
                }
                else if (_Stain.x < 1.5)
                {
                    float2 p = i.uv * 2 - 1;
                    float reach = .74 * (1 - exp(-age / 4.5)) + .1 * smoothstep(3, 40, age);
                    float ragged = (BastionNoise(i.world * 4.5 + _Stain.z) - .5) * .42
                        + (BastionNoise(i.world * 14 + _Stain.z) - .5) * .13;
                    float inside = reach - length(p) + ragged * saturate(reach * 2);
                    cover = smoothstep(0, .022, inside);
                    thick = lerp(.72, 1, smoothstep(0, .2, inside));
                    // The rim of a pool stands up in a bead and catches the light.
                    lean = normalize(p + 1e-4) * (1 - smoothstep(.004, .07, inside)) * .55;
                }
                else
                {
                    float x = (i.uv.x - .5) * i.span.x, y = (1 - i.uv.y) * i.span.y;
                    float head = (i.span.y - i.span.x * .5) * (1 - exp(-age * .32));
                    float sway = (BastionNoise(float3(y * 14, _Stain.z, 0)) - .5) * i.span.x * .55;
                    float half_ = i.span.x * (.15 + .2 * BastionNoise(float3(y * 31, _Stain.z, 3)));
                    float body = y < head ? 1 - smoothstep(half_ * .65, half_, abs(x - sway)) : 0;
                    float2 bead = float2(x - sway, (y - head) * .75);
                    float radius = i.span.x * .36;
                    float drop = 1 - smoothstep(radius * .7, radius, length(bead));
                    cover = max(body, drop) * smoothstep(0, i.span.x * .6, y);
                    thick = cover * (drop > body ? 1 : .55);
                    lean = float2(clamp((x - sway) / radius, -1, 1), 0) * .5;
                }
                cover *= _Stain.w;
                clip(cover - .004);

                // Thin blood is red, deep blood nearly black; both go brown as
                // they dry and lose their shine, a pool much later than a spot.
                float dried = smoothstep(20, 100, age) * (_Stain.x > .5 && _Stain.x < 1.5 ? .35 : 1);
                half3 colour = lerp(half3(.15, .0065, .0042), half3(.026, .0007, .0006), saturate(thick));
                colour = lerp(colour, colour * half3(.55, .95, .95), dried);
                half smooth = lerp(_Stain.x > .5 && _Stain.x < 1.5 ? .9 : .74, .34, dried);
                #if defined(UNITY_COLORSPACE_GAMMA)
                    colour = LinearToGammaSpace(colour);
                #endif

                float3 normal = normalize(i.normal + i.side * lean.x + i.along * lean.y);
                Buffers o;
                o.diffuse = half4(colour * unity_ColorSpaceDielectricSpec.a, cover);
                o.spec = half4(unity_ColorSpaceDielectricSpec.rgb, smooth * saturate(cover * 1.5));
                o.normal = half4(normal * .5 + .5, cover);
                o.emission = 0;
                return o;
            }
            ENDCG
        }
    }
}
