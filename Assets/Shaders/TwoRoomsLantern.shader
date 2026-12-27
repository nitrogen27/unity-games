Shader "WolfMini/Two Rooms Lantern"
{
    Properties
    {
        [PerRendererData] _Bulb ("Linear lamp power", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        CGPROGRAM
        #pragma target 4.5
        #pragma surface surf Standard fullforwardshadows vertex:vert
        float3 _Bulb;
        struct Input
        {
            float3 localPos;
            float3 localNormal;
            float kind;
        };
        void vert(inout appdata_full v, out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input,o);
            o.localPos = v.vertex.xyz;
            o.localNormal = v.normal;
            o.kind = v.color.r;
        }
        float Hash(float3 v)
        {
            v = frac(v * float3(.1031,.1030,.0973));
            v += dot(v,v.yzx + 33.33);
            return frac((v.x+v.y)*v.z);
        }
        void surf(Input i, inout SurfaceOutputStandard o)
        {
            float3 p = i.localPos;
            float3 n = normalize(i.localNormal);
            float3 view = normalize(ObjSpaceViewDir(float4(p,1)));
            float grain = Hash(floor(p*810))-.5;
            float wear = Hash(floor(p*174))-.5;
            float edge = 1 - saturate(dot(n,view));
            // Linear radiance of the opal glass per unit of lamp intensity. The
            // true value is pi / 0.109 m2 = 29. Like a dimmed practical it is
            // shown lower, close to the end of the film's range.
            const float Glass = 1.5;
            // The quarter that faces the wall is covered by the reflector.
            bool reflector = i.kind > .9 && p.z > abs(p.x) && p.y > -.2;
            if (i.kind > .9 && !reflector)
            {
                float az = atan2(p.z,p.x);
                float ribs = .5+.5*cos(az*60);
                float axial = 1-smoothstep(.025,.195,abs(p.y+.025));
                float facing = saturate(dot(n,view));
                float core = pow(facing,4)*axial;
                float rib = .10*ribs + .30*pow(ribs,7) + .05*grain;
                float hood = 1-.72*smoothstep(.07,.19,p.y);
                // Fluted opal glass lit by the bulb. Grazing rays travel longer
                // through the glass and lose more blue.
                float3 path = lerp(float3(1,.90,.74),1,facing);
                o.Emission = _Bulb * path * (Glass * hood * (.28 + .34*facing + .75*core + rib));
                o.Albedo = float3(.20,.17,.13);
                o.Metallic = .04;
                o.Smoothness = .79;
            }
            else
            {
                float brass = step(.3,i.kind) * !reflector;
                float3 tint = lerp(float3(.14,.127,.10),float3(.52,.315,.147),brass);
                float tarnish = .94+.27*grain+.23*wear;
                o.Albedo = tint*tarnish;
                o.Metallic = lerp(.68,.86,brass);
                o.Smoothness = .49+.15*brass+.15*grain+.07*wear;
                // The guard and the rim stand close to the large glass and reflect
                // it. The fixture has no independent emission.
                float3 toLight = normalize(-p);
                float form = .5+.5*dot(n,toLight);
                float mirror = pow(saturate(dot(reflect(-view,n),toLight)),14);
                float3 metal = GammaToLinearSpace(tint*tarnish);
                float3 reflection = metal*(form*form) + lerp(metal,1,pow(edge,5))*(.30*mirror);
                o.Emission = reflector ? 0 : _Bulb * reflection * (Glass / (1+19*dot(p,p)));
            }
        }
        ENDCG
    }
    FallBack "Diffuse"
}
