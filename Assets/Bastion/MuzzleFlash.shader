Shader "WolfMini/Bastion/Muzzle Flash"
{
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" }
        Pass
        {
            Cull Off
            ZWrite Off
            Blend One One
            ColorMask RGB
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"

            struct Varyings
            {
                float4 position : SV_POSITION;
                half4 color : COLOR0;
            };

            Varyings Vert(appdata_full v)
            {
                Varyings o;
                o.position = UnityObjectToClipPos(v.vertex);
                o.color = v.color;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                // Three overlapping fans fade toward their tips in the HDR buffer.
                half a = i.color.a * i.color.a;
                return half4(i.color.rgb * half3(2.4, .58, .12) * a, 0);
            }
            ENDCG
        }
    }
}
