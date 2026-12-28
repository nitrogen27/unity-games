Shader "WolfMini/Two Rooms Pendant"
{
    Properties
    {
        [NoScaleOffset] _BaseMap ("Surface grain", 2D) = "white" {}
        [NoScaleOffset] _ReededOpal ("Reeded opal glass", 2D) = "white" {}
        [PerRendererData] _Bulb ("Source power", Vector) = (0,0,0,0)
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
            TEXTURE2D(_ReededOpal); SAMPLER(sampler_ReededOpal);
            float3 _Bulb;

            void RoomMaterial(RoomVaryings i, float3 viewWS, inout SurfaceData o, inout float3 normalWS)
            {
                float3 n = normalize(i.normalOS);
                float3 v = normalize(TransformWorldToObjectDir(viewWS, false));
                float facing = saturate(dot(n,v));
                if (i.kind > .9)
                {
                    // Opal diffuser shaded by its retaining collar.
                    float glass = SAMPLE_TEXTURE2D(_ReededOpal, sampler_ReededOpal, i.uv).g;
                    float rib = smoothstep(.60,1,glass);
                    float collar = 1-.47*smoothstep(.03,.065,i.positionOS.y);
                    o.albedo = float3(.68,.66,.62);
                    o.smoothness = .58+.08*rib;
                    o.emission = _Bulb * collar * (.51+.49*facing) * (.345+.095*rib);
                }
                else
                {
                    // Graphite drum, brushed retaining rings, recessed reflector.
                    float grain = saturate(3*SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv*float2(3,1)).g-.35);
                    bool reflector = i.kind > .6, lip = i.kind > .36 && !reflector;
                    float3 base = reflector ? float3(.66,.65,.62) :
                        lip ? float3(.49,.48,.46) : float3(.255,.26,.27);
                    base *= .93+.13*grain;
                    o.albedo = base;
                    o.metallic = reflector ? .59 : .84;
                    o.smoothness = (lip ? .61 : .4)+.15*grain;
                    // Local light reflected by the inner ring and underside.
                    // The outside of the housing is shielded by the rim.
                    float3 l = normalize(-i.positionOS);
                    float cosine = saturate(dot(n,l));
                    float highlight = pow(saturate(dot(reflect(-v,n),l)),18);
                    float3 rho = SRGBToLinear(base);
                    float visible = 1-smoothstep(.088,.115,i.positionOS.y);
                    o.emission = _Bulb * rho * visible * (.14*cosine+.38*highlight);
                }
                o.albedo = SRGBToLinear(o.albedo);
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
        UsePass "Universal Render Pipeline/Lit/DepthOnly"
        UsePass "Universal Render Pipeline/Lit/DepthNormals"
        UsePass "Universal Render Pipeline/Lit/MotionVectors"
    }
}
