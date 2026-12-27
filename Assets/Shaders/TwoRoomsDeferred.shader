// Replaces Internal-DeferredShading while TwoRoomsFilm is enabled. Without
// TWO_ROOMS_LINEAR it is the built-in shader. With it, the material and light
// colours are decoded first, so direct light adds up in linear radiance even
// though the project itself stays in the Gamma colour space.
Shader "Hidden/Wolf/Two Rooms Deferred"
{
    Properties
    {
        _LightTexture0 ("", any) = "" {}
        _LightTextureB0 ("", 2D) = "" {}
        _ShadowMapTexture ("", any) = "" {}
        _SrcBlend ("", Float) = 1
        _DstBlend ("", Float) = 1
    }
    SubShader
    {
        Pass
        {
            ZWrite Off
            Blend [_SrcBlend] [_DstBlend]
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert_deferred
            #pragma fragment Frag
            #pragma multi_compile_lightpass
            #pragma multi_compile ___ UNITY_HDR_ON
            #pragma multi_compile _ TWO_ROOMS_LINEAR
            #pragma multi_compile _ TWO_ROOMS_RAYS
            #pragma exclude_renderers nomrt
            #include "UnityCG.cginc"
            #include "UnityDeferredLibrary.cginc"
            #include "UnityPBSLighting.cginc"
            #include "UnityStandardUtils.cginc"
            #include "UnityGBuffer.cginc"
            #include "UnityStandardBRDF.cginc"
            #include "TwoRoomsLight.cginc"

            sampler2D _CameraGBufferTexture0, _CameraGBufferTexture1, _CameraGBufferTexture2;

            #if !defined(TWO_ROOMS_LINEAR)

            half4 CalculateLight(unity_v2f_deferred i)
            {
                float3 wpos;
                float2 uv;
                float atten, fadeDist;
                UnityLight light;
                UNITY_INITIALIZE_OUTPUT(UnityLight, light);
                UnityDeferredCalculateLightParams(i, wpos, uv, light.dir, atten, fadeDist);
                light.color = _LightColor.rgb * atten;

                UnityStandardData data = UnityStandardDataFromGbuffer(
                    tex2D(_CameraGBufferTexture0, uv), tex2D(_CameraGBufferTexture1, uv), tex2D(_CameraGBufferTexture2, uv));
                float3 eyeVec = normalize(wpos - _WorldSpaceCameraPos);
                half oneMinusReflectivity = 1 - SpecularStrength(data.specularColor.rgb);
                UnityIndirect ind;
                UNITY_INITIALIZE_OUTPUT(UnityIndirect, ind);
                ind.diffuse = 0;
                ind.specular = 0;
                return UNITY_BRDF_PBS(data.diffuseColor, data.specularColor, oneMinusReflectivity,
                    data.smoothness, data.normalWorld, -eyeVec, light, ind);
            }

            #else

            float _TwoRoomsFrame;
            float4 _TwoRoomsBeam, _TwoRoomsWindow;
            #if defined(TWO_ROOMS_RAYS)
            // Visible part of the lamp and of the sun, see TwoRoomsRayTracing.
            Texture2D<float4> _RayShadow;
            #endif

            // The hue is display-encoded, the brightness scales linearly.
            float3 LightPower()
            {
                float peak = max(max(_LightColor.r,_LightColor.g), max(_LightColor.b,1e-5));
                return peak * GammaToLinearSpace(_LightColor.rgb / peak);
            }

            #if (defined(POINT) || defined(POINT_COOKIE)) && defined(SHADOWS_CUBE) && defined(SHADOWS_CUBE_IN_DEPTH_TEX) && (!defined(TWO_ROOMS_RAYS) || defined(POINT))
            #define LAMP_SHADOW 1
            // The comparison needs derivatives on the other APIs.
            #if defined(SHADER_API_METAL) || defined(SHADER_API_D3D11)
                #define SKIP [branch]
            #else
                #define SKIP
            #endif
            SamplerState shadow_point_clamp_sampler;

            float Major(float3 w)
            {
                w = abs(w);
                return max(w.x, max(w.y,w.z));
            }

            // Distance from the bulb to the first caster along w.
            float Caster(float3 w)
            {
                float z = _ShadowMapTexture.SampleLevel(shadow_point_clamp_sampler, w, 0).r;
                #if defined(UNITY_REVERSED_Z)
                    z = 1 - z;
                #endif
                return length(w) / Major(w) * _LightProjectionParams.y / min(-1e-6, z + _LightProjectionParams.x);
            }

            float Lit(float3 w, float distance)
            {
                float z = _LightProjectionParams.y * length(w) / (distance * Major(w)) - _LightProjectionParams.x;
                #if defined(UNITY_REVERSED_Z)
                    z = 1 - z;
                #endif
                return UNITY_SAMPLE_TEXCUBE_SHADOW(_ShadowMapTexture, float4(w,z));
            }

            // Penumbra of the glass itself. First find the mean distance of the
            // casters, then average over the part of the glass they can cover.
            float LampShadow(float3 vec, float3 n, float2 pixel)
            {
                const int Search = 12, Samples = 24;
                float dist = length(vec);
                float3 dir = vec / dist;
                float3 u = normalize(cross(dir,float3(0,1,0)) + float3(1e-4,0,0)), v = cross(u,dir);
                // The rooms are axis-aligned. A plane through the receiver keeps
                // surfaces at grazing incidence from shadowing themselves.
                float3 a = abs(n), axis = step(a.yzx,a) * step(a.zxy,a);
                float plane = dot(axis,vec);
                float turn = 6.2831853 * frac(52.9829189 *
                    frac(dot(pixel + 5.588238*_TwoRoomsFrame, float2(.06711056,.00583715))));

                #if defined(POINT)
                    const float2 glassSize = DomeSize;
                    const float nearestCaster = 2.8;
                #else
                    const float2 glassSize = LampSize;
                    const float nearestCaster = .7;
                #endif
                float2 reach = glassSize * max(0, 1/nearestCaster - 1/dist);
                float sum = 0, hits = 0;
                [unroll] for (int k = 0; k < Search; ++k)
                {
                    float2 d = sqrt((k+.5)/Search) * reach;
                    float3 w = dir + u*(d.x*cos(turn+2.399963*k)) + v*(d.y*sin(turn+2.399963*k));
                    float own = plane * length(w) / dot(axis,w);
                    own = own > 0 ? min(own,1.6*dist) : 1.6*dist;
                    float z = Caster(w), hit = step(z, own*.985 - .012);
                    sum += z*hit;
                    hits += hit;
                }
                // Fully lit or fully covered: most of the picture.
                float visibility = hits < 1 ? 1 : 0;
                SKIP if (hits >= 1 && hits < Search)
                {
                    float front = sum / hits;
                    float2 spread = glassSize * max(0, 1/front - 1/dist);
                    float lit = 0;
                    [unroll] for (int j = 0; j < Samples; ++j)
                    {
                        // Denser in the middle: the opal glass is brightest there.
                        float2 d = 1.12 * pow((j+.5)/Samples,.72) * spread;
                        float3 w = dir + u*(d.x*cos(turn+2.399963*j)) + v*(d.y*sin(turn+2.399963*j));
                        float own = plane * length(w) / dot(axis,w);
                        own = own > 0 ? own*.985 - .012 : 1e3;
                        lit += Lit(w, min(own, .5*(front+dist)));
                    }
                    visibility = lit / Samples;
                }
                return visibility;
            }
            #endif

            half4 CalculateLight(unity_v2f_deferred i)
            {
                float3 p, l, s;
                float2 uv;
                float atten, energy = 1;

                #if defined(POINT) || defined(POINT_COOKIE)
                    uv = i.uv.xy / i.uv.w;
                    float3 ray = i.ray * (_ProjectionParams.z / i.ray.z);
                    float depth = Linear01Depth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,uv));
                    p = mul(unity_CameraToWorld, float4(ray*depth,1)).xyz;
                #else
                    float fade;
                    half3 dir;
                    UnityDeferredCalculateLightParams(i, p, uv, dir, atten, fade);
                    l = s = dir;
                    #if defined(TWO_ROOMS_RAYS) && (defined(DIRECTIONAL) || defined(DIRECTIONAL_COOKIE))
                        atten = _RayShadow[uint2(i.pos.xy)].y;
                    #endif
                #endif

                #if defined(POINT) || defined(POINT_COOKIE)
                    float visible = Portal(p,_LightPos.xyz,.025);
                    if (visible <= 0) return half4(0,0,0,1);
                #elif defined(DIRECTIONAL) || defined(DIRECTIONAL_COOKIE)
                    if (!SunPath(p,_TwoRoomsBeam,_TwoRoomsWindow)) return half4(0,0,0,1);
                #endif

                // The buffers hold display-encoded reflectance with the
                // dielectric F0 of the Gamma workflow (0.2209 = sRGB of 0.04).
                float4 gloss = tex2D(_CameraGBufferTexture1,uv);
                float3 albedo = GammaToLinearSpace(tex2D(_CameraGBufferTexture0,uv).rgb / .7790837) * .96;
                float3 specular = GammaToLinearSpace(gloss.rgb);
                float3 n = normalize(tex2D(_CameraGBufferTexture2,uv).rgb*2-1);
                float3 v = normalize(_WorldSpaceCameraPos - p);
                float perceptual = 1 - gloss.a;
                float rough = max(.002, perceptual*perceptual);

                #if defined(POINT) || defined(POINT_COOKIE)
                    float3 vec = p - _LightPos.xyz;
                    float r2 = max(1e-4,dot(vec,vec)), dist = sqrt(r2);
                    l = -vec / dist;
                    // Only the wall lantern has a photometric cookie. Each plain
                    // point is an opal bowl, with its own shadow map and profile.
                    atten = visible * LampFalloff(r2,_LightPos.w);
                    #if defined(POINT_COOKIE)
                        const float radius = LampSize.x;
                        atten *= smoothstep(.27,.37,dist)*texCUBElod(_LightTexture0, float4(mul(unity_WorldToLight,float4(p,1)).xyz,0)).w;
                    #else
                        const float radius = DomeSize.x;
                        atten *= DomeIrradiance(l.y,dist);
                    #endif
                    #if defined(TWO_ROOMS_RAYS) && defined(POINT_COOKIE)
                        atten *= _RayShadow[uint2(i.pos.xy)].x;
                    #elif defined(LAMP_SHADOW)
                        atten *= dot(n,l) > -.2 ? LampShadow(vec, n, i.pos.xy) : 0;
                    #endif
                    // Highlight of a sphere instead of a point.
                    float3 mirror = reflect(-v,n);
                    float3 offset = vec - dot(vec,mirror)*mirror;
                    s = normalize(offset * saturate(radius / max(1e-4,length(offset))) - vec);
                    energy = rough / saturate(rough + radius/(2*dist));
                    energy *= energy;
                #endif

                float3 h = normalize(l+v), hs = normalize(s+v);
                float nv = abs(dot(n,v)), nl = saturate(dot(n,l)), ns = saturate(dot(n,s));
                float3 rgb = albedo * (DisneyDiffuse(nv,nl,saturate(dot(l,h)),perceptual) * nl);
                rgb += FresnelTerm(specular,saturate(dot(s,hs))) * (energy * UNITY_PI * ns *
                    SmithJointGGXVisibilityTerm(ns,nv,rough) * GGXTerm(saturate(dot(n,hs)),rough));
                return half4(rgb * LightPower() * atten, 1);
            }
            #endif

            #ifdef UNITY_HDR_ON
            half4
            #else
            fixed4
            #endif
            Frag(unity_v2f_deferred i) : SV_Target
            {
                half4 c = CalculateLight(i);
                #ifdef UNITY_HDR_ON
                return c;
                #else
                return exp2(-c);
                #endif
            }
            ENDCG
        }

        // Final decode of the LDR light buffer.
        Pass
        {
            ZTest Always Cull Off ZWrite Off
            Stencil
            {
                ref [_StencilNonBackground]
                readmask [_StencilNonBackground]
                compback equal
                compfront equal
            }
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma exclude_renderers nomrt
            #include "UnityCG.cginc"
            sampler2D _LightBuffer;
            struct Varyings
            {
                float4 vertex : SV_POSITION;
                float2 texcoord : TEXCOORD0;
            };
            Varyings Vert(float4 vertex : POSITION, float2 texcoord : TEXCOORD0)
            {
                Varyings o;
                o.vertex = UnityObjectToClipPos(vertex);
                o.texcoord = texcoord.xy;
                #ifdef UNITY_SINGLE_PASS_STEREO
                    o.texcoord = TransformStereoScreenSpaceTex(o.texcoord, 1.0f);
                #endif
                return o;
            }
            fixed4 Frag(Varyings i) : SV_Target { return -log2(tex2D(_LightBuffer, i.texcoord)); }
            ENDCG
        }
    }
    Fallback Off
}
