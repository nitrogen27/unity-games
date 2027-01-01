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
            static const int Search = 12, Samples = 24;
            SamplerState shadow_point_clamp_sampler;

            float MapSize()
            {
                float width, height;
                _ShadowMapTexture.GetDimensions(width, height);
                return width;
            }

            float Caster(float3 w, uint lamp)
            {
                float z = _ShadowMapTexture.SampleLevel(shadow_point_clamp_sampler, w, 0).r;
                #if defined(UNITY_REVERSED_Z)
                    z = 1 - z;
                #endif
                return _LightProjectionParams.y / min(-1e-6, z + _LightProjectionParams.x);
            }

            float Lit(float3 w, float distance, uint lamp)
            {
                float z = _LightProjectionParams.y / distance - _LightProjectionParams.x;
                #if defined(UNITY_REVERSED_Z)
                    z = 1 - z;
                #endif
                return UNITY_SAMPLE_TEXCUBE_SHADOW(_ShadowMapTexture, float4(w,z));
            }
            #endif
            #include "TwoRoomsLampLight.cginc"

            // A muzzle flash of BastionPistol is a point light told from the lamp by
            // its range. Its flame is small and has no fitting around it.
            static const float FlameRange = 8;
            static const float2 FlameSize = float2(.03,.03);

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
                float ns;

                #if defined(POINT) || defined(POINT_COOKIE)
                    float3 vec = p - _LightPos.xyz;
                    float r2 = max(1e-4,dot(vec,vec)), dist = sqrt(r2);
                    l = -vec / dist;
                    bool flame = abs(_LightPos.w*FlameRange*FlameRange - 1) < .001;
                    float2 glass = flame ? FlameSize : LampSize;
                    // A flame is softened up close, so the weapon beside it does
                    // not burn out. The lamp does not light its own fitting.
                    atten = visible * (flame ? LampFalloff(max(r2,.16),_LightPos.w)
                        : LampFalloff(r2,_LightPos.w) * smoothstep(.27,.37,dist));
                    #if defined(POINT_COOKIE)
                        atten *= texCUBElod(_LightTexture0, float4(mul(unity_WorldToLight,float4(p,1)).xyz,0)).w;
                    #endif
                    #if defined(TWO_ROOMS_RAYS) && defined(POINT_COOKIE)
                        atten *= _RayShadow[uint2(i.pos.xy)].x;
                    #elif defined(LAMP_SHADOW)
                        atten *= dot(n,l) > -.2 ? LampShadow(vec, dist, n, Grain(i.pos.xy), glass, flame ? .2 : .7, 0) : 0;
                    #endif
                    s = SphereHighlight(vec, dist, n, v, perceptual, glass.x, energy);
                #endif

                ns = saturate(dot(n,s));
                return half4(Reflected(albedo, specular, perceptual, n, v, l, s, ns, energy) * LightPower() * atten, 1);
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
