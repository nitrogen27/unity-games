Shader "Hidden/Wolf/Two Rooms Light Scattering"
{
    Properties { [NoScaleOffset] _Transport ("Unit light response", 2D) = "black" {} }
    SubShader
    {
        Tags { "Queue" = "Transparent+40" "RenderType" = "Transparent" }
        GrabPass { "_TwoRoomsOpaque" }
        Pass
        {
            Cull Off ZTest Always ZWrite Off
            Blend Off
            ColorMask RGB
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ TWO_ROOMS_RAYS
            #include "UnityCG.cginc"
            #include "TwoRoomsTransfer.cginc"
            #include "TwoRoomsRays.cginc"

            // Everything here is linear radiance. TwoRoomsFilm develops the sum.
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            sampler2D _TwoRoomsOpaque;

            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 ray : TEXCOORD1;
                float2 grab : TEXCOORD2;
            };

            Varyings Vert(uint id : SV_VertexID)
            {
                Varyings o;
                float2 ndc = float2((id << 1) & 2, id & 2) * 2 - 1;
                o.position = float4(ndc, UNITY_NEAR_CLIP_VALUE, 1);
                o.uv = ComputeScreenPos(o.position).xy;
                o.grab = ComputeGrabScreenPos(o.position).xy;
                float2 xy = (ndc + float2(UNITY_MATRIX_P._m02, UNITY_MATRIX_P._m12)) /
                            float2(UNITY_MATRIX_P._m00, UNITY_MATRIX_P._m11);
                o.ray = mul((float3x3)UNITY_MATRIX_I_V, float3(xy, -1));
                return o;
            }

            sampler2D _CameraGBufferTexture0, _CameraGBufferTexture1, _CameraGBufferTexture2;

            // Integrate the visible window once for both the diffuse and the
            // specular response. The form factor uses the uncovered area of
            // the aperture, in the same units as the diffuse transport bake.
            float3 WindowReturn(float3 p, float3 n, float3 v, float3 albedo, float4 spec)
            {
                if (p.z < 0 && _Door <= 0) return 0;
                float4 window = VisibleWindow(p);
                float2 size = max(0, window.yw - window.xz);
                float area = size.x * size.y * (1 - 16*_Bars.z / (_Opening.w-_Opening.z)) / 8;
                float NoV = max(.001, dot(n,v));
                float a2 = max(.004, Square(Square(1-spec.a)));
                float3 sum = 0;
                [unroll] for (int k = 0; k < 8; ++k)
                {
                    float2 uv = (float2(k%2, k/2) + .5) / float2(2,4);
                    float3 w = float3(_Beam.x, window.xz + uv*size);
                    float3 delta = w-p;
                    float r2 = max(.0001,dot(delta,delta));
                    float3 l = delta * rsqrt(r2);
                    float NoL = saturate(dot(n,l));
                    float solidAngle = area * saturate(-l.x) / (r2 + area/UNITY_PI);
                    #if defined(TWO_ROOMS_RAYS)
                        const float visibility = 1;
                    #else
                        float visibility = Portal(p,w,.12);
                    #endif
                    float3 h = (l+v) * rsqrt(max(.00001,dot(l+v,l+v)));
                    float NoH = saturate(dot(n,h));
                    // Broaden the GGX lobe by the solid angle of one sample.
                    float width = min(1,a2 + solidAngle/(4*UNITY_PI));
                    float D = width / (UNITY_PI * Square(1+(width-1)*NoH*NoH));
                    float G = .5 / max(.0001,
                        NoL * sqrt(width + (1-width)*NoV*NoV) +
                        NoV * sqrt(width + (1-width)*NoL*NoL));
                    float3 F = lerp(spec.rgb,1,pow(1-saturate(dot(v,h)),5));
                    #if defined(TWO_ROOMS_RAYS)
                        // The mirror rays see the window itself in smooth surfaces.
                        F *= smoothstep(.15,.4,1-spec.a);
                    #endif
                    sum += (albedo/UNITY_PI + D*G*F) * (NoL * solidAngle * visibility);
                }
                return sum * _Sky;
            }

            #if defined(TWO_ROOMS_RAYS)

            // Light gathered by TwoRoomsRayTracing.compute: the diffuse light once
            // per 2x2 pixels, the reflections for every pixel.
            Texture2D<uint2> _RayPlanes;
            Texture2D<float4> _RayLight, _RayMoment, _RayMirror;

            // Bilinear, but only from pixels in the plane of this surface.
            void Gathered(int2 px, out float3 plane, out float4 light, out float3 moment)
            {
                uint2 own = _RayPlanes[px];
                float z = asfloat(own.x), sum = 0;
                float3 p = PixelRay(px)*z;
                plane = UnpackDirection(own.y);
                light = 0;
                moment = 0;
                for (uint k = 0; k < 4; ++k)
                {
                    int2 o = int2(k & 1, k >> 1), q = (px >> 1)+o;
                    float2 f = lerp(1-.5*(px & 1), .5*(px & 1), o);
                    if (any(2*q >= (int2)_ScreenParams.xy)) continue;
                    uint2 other = _RayPlanes[2*q];
                    float gap = dot(plane, PixelRay(2*q)*asfloat(other.x) - p) / (.003+.003*z);
                    float w = f.x*f.y * (exp(-gap*gap) * pow(saturate(dot(plane,UnpackDirection(other.y))),8) + 1e-4);
                    light += w*_RayLight[q];
                    moment += w*_RayMoment[q].xyz;
                    sum += w;
                }
                light /= sum;
                moment /= sum;
            }

            // The window in a smooth surface: directions of the glossy lobe that
            // leave between the bars, other ones in every frame for the TAA.
            float3 MirroredSky(int2 px, float3 p, float3 plane, float3 n, float3 ray, float rough)
            {
                const uint Steps = 8;
                float share = 1-smoothstep(.15,.4,rough), a = max(.002,rough*rough), sum = 0;
                if (share <= 0 || reflect(ray,n).x > 4*a || (p.z < 0 && _Door <= 0)) return 0;
                for (uint k = 0; k < Steps; ++k)
                {
                    float3 h = Facet(-ray,n,a,Sequence(px,Steps*_RayFrame+k,7)), d = reflect(ray,h);
                    if (dot(d,plane) <= 0) continue;
                    // Every direction stands for its share of the lobe.
                    float spread = min(.5,rsqrt(UNITY_PI*Steps*Density(n,-ray,h,a))), ahead, open = WindowAhead(p,d,spread,ahead);
                    sum += Shafts(p,d) ? open*Transmission(p.z,p.z+d.z*ahead,ahead) : open;
                }
                return _Sky * (share*sum/Steps);
            }

            // Reflectance of a rough surface under even light. Karis 2014,
            // "Physically based shading on mobile".
            float3 EvenReflectance(float3 f0, float rough, float nv)
            {
                float4 r = rough*float4(-1,-.0275,-.572,.022) + float4(1,.0425,1.04,-.04);
                float a = min(r.x*r.x,exp2(-9.28*nv))*r.x + r.y;
                return f0*(-1.04*a+r.z) + 1.04*a+r.w;
            }

            #else

            // Trace one glossy ray against the room bounds. Use the same portal
            // for the reflected window, the moving door, and the diffuse light.
            float3 Reflection(float3 p, float3 d)
            {
                float3 side = step(0,d) * 2 - 1;
                float3 inv = side / max(.0001,abs(d));
                float3 t = (float3(4.153846*side.x,2.1+2.1*side.y,7.7*side.z) - p) * inv;
                float hit = min(t.x,min(t.y,t.z));
                float3 end = p+d*hit;
                float trans = Portal(p,end,.06);
                float3 normal = hit == t.x ? float3(-side.x,0,0) :
                    hit == t.y ? float3(0,-side.y,0) : float3(0,0,-side.z);
                if (trans < .5)
                {
                    end = p - d * p.z*inv.z;
                    end.z = sign(p.z)*.49;
                    normal = float3(0,0,sign(p.z));
                }
                float3 reflected = FaceLight(end,normal,true);
                // A reflected ray can see scattered daylight only up to the
                // first solid surface, including the moving leaf.
                if (p.y < .034 && d.y > 0)
                {
                    float distance = length(end-p);
                    reflected = reflected * Transmission(p.z,end.z,distance) + ShaftRadiance(p,d,distance,12);
                }
                return reflected;
            }

            #endif

            float3 Bounce(float2 uv, float3 p, float3 ray)
            {
                float4 diffuse = tex2D(_CameraGBufferTexture0,uv);
                float4 spec = tex2D(_CameraGBufferTexture1,uv);
                float3 n = normalize(tex2D(_CameraGBufferTexture2,uv).rgb*2-1);
                #if defined(UNITY_COLORSPACE_GAMMA)
                    // The deferred buffers contain display-space material colours
                    // in this project. Multiply reflected flux by linear albedo.
                    diffuse.rgb = GammaToLinearSpace(diffuse.rgb / (1 - unity_ColorSpaceDielectricSpec.r)) * .96;
                    spec.rgb = GammaToLinearSpace(spec.rgb);
                #endif
                float rough = 1 - spec.a;
                #if defined(TWO_ROOMS_RAYS)
                    float3 plane, moment;
                    float4 light, mirror = _RayMirror[uv*_ScreenParams.xy];
                    Gathered(uv*_ScreenParams.xy, plane, light, moment);
                    // The relief turns the surface towards or away from that light.
                    float3 even = light.rgb * clamp(dot(n,moment) / max(1e-6,dot(plane,moment)), 0, 2);
                    float3 window = WindowReturn(p,n,-ray,diffuse.rgb,spec) * light.a;
                    mirror.rgb = lerp(even,mirror.rgb,saturate(2*mirror.a)*smoothstep(.65,.45,rough)) + MirroredSky(uv*_ScreenParams.xy,p,plane,n,ray,rough) * saturate(8*light.a);
                    return (diffuse.rgb*even + window + mirror.rgb*EvenReflectance(spec.rgb,rough,saturate(dot(-ray,n)))) * diffuse.a;
                #else
                float3 indirect = FaceLight(p,n,false);
                float3 result = diffuse.rgb * indirect;
                result += WindowReturn(p,n,-ray,diffuse.rgb,spec);
                float f = pow(1-saturate(dot(-ray,n)),5);
                float3 fresnel = lerp(spec.rgb,max(spec.rgb,spec.a),f);
                float3 reflection = Reflection(p,reflect(ray,n));
                // As the reflection broadens it approaches the hemisphere average.
                // One mirror ray would turn the relief of the stone into speckles.
                reflection = lerp(reflection,indirect,smoothstep(.2,.65,rough));
                return (result + reflection * fresnel * (1-.7*rough*rough)) * diffuse.a;
                #endif
            }

            // Single scattering from the lamp along the visible ray, with the
            // same falloff, distribution and door as its direct light. Equal
            // steps of the angle seen from the bulb follow the inverse square.
            float3 LampScatter(float3 eye, float3 ray, float end)
            {
                const int Steps = 10;
                if (eye.z > 0 && _Door <= 0) return 0;
                float3 toLamp = _Lamp.xyz - eye;
                float nearest = dot(toLamp,ray);
                float height = sqrt(max(1e-4, dot(toLamp,toLamp) - nearest*nearest));
                float first = atan2(-nearest,height), last = atan2(end-nearest,height);
                float sum = 0;
                [unroll] for (int k = 0; k < Steps; ++k)
                {
                    float s, c;
                    sincos(lerp(first,last,(k+.5)/Steps), s, c);
                    float r = height/c, t = nearest + r*s;
                    float3 p = eye + ray*t;
                    float power = Distribution(p-_Lamp.xyz);
                    float depth = OpticalDepth(eye.z,p.z,t) + OpticalDepth(p.z,_Lamp.z,r);
                    sum += Extinction(p.z) * Phase(-s) * power * exp(-depth) *
                        r*r * LampFalloff(r*r,1/Square(_Lamp.w)) * Portal(p,_Lamp.xyz,.12);
                }
                return _Tungsten * (.25 * sum * (last-first) / (Steps*height));
            }

            // Estimate local occlusion from nearby opaque depth. The comparison
            // with the receiving plane keeps flat floors and walls neutral.
            float Contact(float2 uv, float3 ray, float z)
            {
                float3 v = mul((float3x3)UNITY_MATRIX_V,ray);
                float3 p = v*z;
                float3 n = cross(ddx(p),ddy(p));
                n *= rsqrt(max(dot(n,n),1e-14));
                if (dot(n,v)>0) n = -n;
                float2 lens = float2(UNITY_MATRIX_P._m00,UNITY_MATRIX_P._m11*_ProjectionParams.x);
                float2 stepUV = .5 * lens / z;
                float2 axis = float2(.9063,.4226);
                float sum = 0;
                [unroll] for (int j=0;j<12;j++)
                {
                    float rho = (j+.5)/12;
                    float2 d = axis*(.010+rho*rho*.37);
                    float depth = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, uv+d*stepUV));
                    float3 dv = v * (depth-z) + float3(d*(depth/z),0);
                    float sqrLen = dot(dv,dv);
                    float angular = saturate(dot(n,dv) * rsqrt(.000002+sqrLen) - .07);
                    sum += angular * saturate(1-sqrLen*2.7);
                    axis = float2(-.73737*axis.x-.67549*axis.y,.67549*axis.x-.73737*axis.y);
                }
                return min(.62, sum*.178);
            }

            float4 Frag(Varyings i) : SV_Target
            {
                float raw = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, i.uv);
                float len = length(i.ray);
                float3 ray = i.ray / len;
                float depth = LinearEyeDepth(raw);
                float end = min(30, depth * len);
                #if defined(TWO_ROOMS_RAYS)
                    const float occlusion = 0;
                #else
                    float occlusion = Contact(i.uv, i.ray, depth);
                #endif
                float3 eye = _WorldSpaceCameraPos;
                float3 p = eye + ray*end;
                // The door track and the lintel straddle both interiors. Where
                // the leaf blocks the ray, use the near side's light transfer.
                if (abs(p.z) < .56 && Portal(eye,p,.001) < .5)
                    p.z = sign(eye.z)*max(abs(p.z),.001);
                // Occlusion from the hemisphere concerns reflected light only. The
                // direct light has its own shadows.
                float3 surface = tex2D(_TwoRoomsOpaque,i.grab).rgb + Bounce(i.uv,p,ray) * (1-occlusion);
                if (end > 20)
                {
                    surface = _Sky;
                    end = min(end, abs((_Beam.x-eye.x) / min(-.0001,ray.x)));
                }

                float3 rgb = surface * Transmission(eye.z,eye.z+ray.z*end,end);
                rgb += ShaftRadiance(eye,ray,end,36) + LampScatter(eye,ray,end);
                return float4(rgb,1);
            }
            ENDCG
        }
    }
    Fallback Off
}
