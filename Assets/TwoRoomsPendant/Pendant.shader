Shader "WolfMini/Two Rooms Pendant"
{
    Properties
    {
        [NoScaleOffset] _MainTex ("Surface grain", 2D) = "white" {}
        [NoScaleOffset] _ReededOpal ("Reeded opal glass", 2D) = "white" {}
        [PerRendererData] _Bulb ("Source power", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        CGPROGRAM
        #pragma target 4.5
        #pragma surface surf Standard fullforwardshadows vertex:vert
        sampler2D _MainTex, _ReededOpal;
        float3 _Bulb;

        struct Input
        {
            float2 st;
            float kind;
            float3 p;
            float3 n;
        };
        void vert(inout appdata_full v, out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input,o);
            o.st = v.texcoord.xy;
            o.kind = v.color.r;
            o.p = v.vertex.xyz;
            o.n = v.normal;
        }

        void surf(Input i, inout SurfaceOutputStandard o)
        {
            float3 n = normalize(i.n);
            float3 v = normalize(ObjSpaceViewDir(float4(i.p,1)));
            float facing = saturate(dot(n,v));
            if (i.kind > .9)
            {
                // Opal diffuser shaded by its retaining collar.
                float glass = tex2D(_ReededOpal,i.st).g;
                float rib = smoothstep(.60,1,glass);
                float collar = 1-.47*smoothstep(.03,.065,i.p.y);
                o.Albedo = float3(.68,.66,.62);
                o.Smoothness = .58+.08*rib;
                o.Emission = _Bulb * collar * (.51+.49*facing) * (.345+.095*rib);
            }
            else
            {
                // Graphite drum, brushed retaining rings, recessed reflector.
                float grain = saturate(3*tex2D(_MainTex,i.st*float2(3,1)).g-.35);
                bool reflector = i.kind > .6, lip = i.kind > .36 && !reflector;
                float3 base = reflector ? float3(.66,.65,.62) :
                    lip ? float3(.49,.48,.46) : float3(.255,.26,.27);
                base *= .93+.13*grain;
                o.Albedo = base;
                o.Metallic = reflector ? .59 : .84;
                o.Smoothness = (lip ? .61 : .4)+.15*grain;
                // Local light reflected by the inner ring and underside.
                // The outside of the housing is shielded by the rim.
                float3 l = normalize(-i.p);
                float cosine = saturate(dot(n,l));
                float highlight = pow(saturate(dot(reflect(-v,n),l)),18);
                float3 rho = GammaToLinearSpace(base);
                float visible = 1-smoothstep(.088,.115,i.p.y);
                o.Emission = _Bulb * rho * visible * (.14*cosine+.38*highlight);
            }
        }
        ENDCG
    }
    FallBack "Diffuse"
}
