// Lens and film stock of the TwoRooms camera: linear radiance in, display out.
Shader "Hidden/Wolf/Two Rooms Film"
{
    Properties { _MainTex ("Linear radiance", 2D) = "black" {} }
    CGINCLUDE
    #pragma target 3.5
    #pragma vertex vert_img
    #include "UnityCG.cginc"
    sampler2D _MainTex, _Glare;
    float4 _MainTex_TexelSize;
    float _GlareAmount, _Exposure, _Contrast, _Saturation, _TwoRoomsFrame;
    float3 _Balance;

    float3 Tap(float2 uv, float x, float y) { return tex2D(_MainTex, uv + float2(x,y)*_MainTex_TexelSize.xy).rgb; }

    // 13 taps in five overlapping boxes, stable under camera motion.
    float3 Shrink(float2 uv, bool first)
    {
        float3 a = Tap(uv,-2,2), b = Tap(uv,0,2), c = Tap(uv,2,2);
        float3 d = Tap(uv,-2,0), e = Tap(uv,0,0), f = Tap(uv,2,0);
        float3 g = Tap(uv,-2,-2), h = Tap(uv,0,-2), k = Tap(uv,2,-2);
        float3 m = Tap(uv,-1,1), n = Tap(uv,1,1), o = Tap(uv,-1,-1), q = Tap(uv,1,-1);
        float3 box[5] = { (m+n+o+q)*.25, (a+b+d+e)*.25, (b+c+e+f)*.25, (d+e+g+h)*.25, (e+f+h+k)*.25 };
        float weight[5] = { .5, .125, .125, .125, .125 };
        float3 sum = 0;
        float total = 0;
        [unroll] for (int i = 0; i < 5; ++i)
        {
            // Single bright pixels must not flicker in the first level.
            float w = weight[i] / (first ? 1 + max(box[i].r,max(box[i].g,box[i].b)) * _Exposure : 1);
            sum += box[i]*w;
            total += w;
        }
        return sum / total;
    }
    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma fragment Frag
            float4 Frag(v2f_img i) : SV_Target { return float4(min(Shrink(i.uv,true),6e4),1); }
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma fragment Frag
            float4 Frag(v2f_img i) : SV_Target { return float4(Shrink(i.uv,false),1); }
            ENDCG
        }
        Pass
        {
            // Tent filter of the smaller level, blended over the larger one.
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma fragment Frag
            float4 Frag(v2f_img i) : SV_Target
            {
                float3 sum = 4*Tap(i.uv,0,0) + 2*(Tap(i.uv,-1,0)+Tap(i.uv,1,0)+Tap(i.uv,0,-1)+Tap(i.uv,0,1)) +
                    Tap(i.uv,-1,-1)+Tap(i.uv,1,-1)+Tap(i.uv,-1,1)+Tap(i.uv,1,1);
                return float4(sum/16,.62);
            }
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma fragment Frag

            // AgX (Troy Sobotka), polynomial fit by Benjamin Wrensch. The range is
            // 16.5 stops, and bright saturated light fades to white as on film.
            float3 Film(float3 c)
            {
                const float3x3 inset = float3x3(
                    .842479062253094, .0784335999999992, .0792237451477643,
                    .0423282422610123, .878468636469772, .0791661274605434,
                    .0423756549057051, .0784336, .879142973793104);
                const float3x3 outset = float3x3(
                    1.19687900512017, -.0980208811401368, -.0990297440797205,
                    -.0528968517574562, 1.15190312990417, -.0989611768448433,
                    -.0529716355144438, -.0980434501171241, 1.15107367264116);
                float3 x = saturate((log2(max(mul(inset,c),1e-10)) + 12.47393) / 16.5);
                float3 x2 = x*x, x4 = x2*x2;
                c = 15.5*x4*x2 - 40.14*x4*x + 31.96*x4 - 6.868*x2*x + .4298*x2 + .1191*x - .00232;
                c = pow(max(c,0),_Contrast);
                c = lerp(dot(c,float3(.2126,.7152,.0722)),c,_Saturation);
                // Already display code values, no further encoding.
                return saturate(mul(outset,c));
            }

            float4 Frag(v2f_img i) : SV_Target
            {
                float3 c = lerp(tex2D(_MainTex,i.uv).rgb, tex2D(_Glare,i.uv).rgb, _GlareAmount) * _Exposure;
                // Chromatic adaptation of the film stock to its white balance.
                const float3x3 toLMS = float3x3(.390405,.549941,.00892632, .0708416,.963172,.00135775, .0231082,.128021,.936245);
                const float3x3 toRGB = float3x3(2.85847,-1.62879,-.0248910, -.210182,1.15820,.000324281, -.0418120,-.118169,1.06867);
                c = mul(toRGB, mul(toLMS,c) * _Balance);
                c = Film(max(c,0));
                // One code value of noise keeps the dark gradients free of bands.
                float noise = frac(52.9829189 * frac(dot(i.pos.xy + 5.588238*_TwoRoomsFrame, float2(.06711056,.00583715))));
                return float4(c + (noise-.5)/255, 1);
            }
            ENDCG
        }
    }
    Fallback Off
}
