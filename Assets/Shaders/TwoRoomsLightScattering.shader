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
            #include "UnityCG.cginc"
            #include "TwoRoomsLight.cginc"

            // Everything here is linear radiance. TwoRoomsFilm develops the sum.
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            sampler2D _TwoRoomsOpaque;
            float4 _Beam, _Window, _Bars;
            float4 _Lamp;
            float4x4 _LampSpace;
            samplerCUBE _Distribution;
            float3 _Tungsten, _Daylight, _Sky;
            float2 _Dust;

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

            float Square(float x) { return x * x; }

            // Extinction per metre. The room open to the outside contains more
            // dust than the entry. Both lights use the same medium and phase.
            float Extinction(float z) { return z < 0 ? _Dust.x : _Dust.y; }

            // Henyey-Greenstein relative to isotropic scattering. The cosine is
            // between the travelling light and the direction to the eye.
            float Phase(float cosine)
            {
                const float g = .6;
                float r = rsqrt(1 + g*g - 2*g*cosine);
                return (1-g*g) * r*r*r;
            }

            float OpticalDepth(float z0, float z1, float distance)
            {
                // Fraction of this segment on the far side of the partition.
                float fraction = saturate(max(z0,z1) / max(abs(z1-z0),1e-5));
                return distance * lerp(_Dust.x,_Dust.y,fraction);
            }

            float Transmission(float z0, float z1, float distance) { return exp(-OpticalDepth(z0,z1,distance)); }

            float Hash(float3 p)
            {
                p = frac(p * .1031);
                p += dot(p, p.yzx + 33.33);
                return frac((p.x + p.y) * p.z);
            }

            // In these sheared coordinates parallel window rays become an
            // axis-aligned box, so only the illuminated interval needs sampling.
            float3 ShaftRadiance(float3 eye, float3 ray, float end, int steps)
            {
                float3 origin = float3(eye.x, eye.yz - (eye.x - _Beam.x) * _Beam.yz);
                float3 d = float3(ray.x, ray.yz - ray.x * _Beam.yz);
                float3 rcpD = (step(0, d) * 2 - 1) / max(abs(d), .00001);
                float3 a = (float3(_Beam.w, _Window.x - .55, _Window.z - .55) - origin) * rcpD;
                float3 b = (float3(4.2, _Window.y + .55, _Window.w + .55) - origin) * rcpD;
                float3 lo = min(a, b), hi = max(a, b);
                float start = max(max(lo.x, lo.y), max(lo.z, 0));
                float stop = min(min(hi.x, hi.y), min(hi.z, end));
                if (stop <= start) return 0;
                float segment = (stop - start) / steps;
                float density = 0;
                [loop] for (int i = 0; i < steps; i++)
                {
                    float3 p = origin + d * (start + (i + .5) * segment);
                    float distance = max(0, p.x - _Beam.w);
                    float spread = .026 + distance * .03;
                    float2 border = min(p.yz - _Window.xz, _Window.yw - p.yz);
                    float2 aperture = smoothstep(-spread, spread, border);
                    float bar = abs(frac((p.z - _Bars.x) / _Bars.y + .5) - .5) * _Bars.y;
                    float gap = smoothstep(_Bars.z - spread, _Bars.z + spread, bar);
                    // A soft penumbra extends away from the aperture. Keep dust
                    // in the same world coordinates as the light, not in screen UVs.
                    float fringe = 3.4 * spread;
                    float2 halo = smoothstep(-fringe, fringe, border);
                    float dust = .95 + .17 * sin(29*p.y + 5*p.z) + .19 * sin(11*p.y - 7*p.z);
                    float3 mote = p * 103;
                    float grain = smoothstep(.996, .99995, Hash(floor(mote)));
                    dust += 11 * grain * saturate(1 - 4*dot(frac(mote)-.5, frac(mote)-.5));
                    float lit = lerp(halo.x * halo.y, aperture.x * aperture.y, .58);
                    float t = start + (i+.5)*segment;
                    float z = eye.z + t*ray.z;
                    float lightPath = distance * length(float3(1,_Beam.yz));
                    density += lit * gap * dust * Transmission(eye.z,z,t) * exp(-Extinction(z)*lightPath);
                }
                // The dust is neutral, so the beam keeps the colour of the sun.
                float phase = Phase(-dot(normalize(float3(1,_Beam.yz)),ray));
                return _Daylight * (.25 * phase * Extinction(1) * density * segment);
            }

            // Six faces per interior, two door states for the lamp, the sun and
            // the sky. RGB stores irradiance after reflection, A stores direct
            // irradiance for glossy rays. Six more layers store the moments.
            sampler2D _Transport, _CameraGBufferTexture0, _CameraGBufferTexture1, _CameraGBufferTexture2;
            float _PatchInset, _Door;
            float4 _Opening;
            // Mean reflectance of floor, ceiling, wall and door.
            float4 _Reflectance[4];

            float4 Transfer(float2 uv, int layer)
            {
                uv.y += layer / 12.0;
                return lerp(tex2Dlod(_Transport,float4(uv,0,0)),
                    tex2Dlod(_Transport,float4(uv + float2(0,1/12.0),0,0)),_Door);
            }

            float DirectionalWeight(float3 n, float4 moment)
            {
                // Normalize against the geometric face, so a smooth surface
                // reproduces the integrated irradiance from the radiosity solve.
                return clamp(dot(n, moment.xyz) / max(moment.w, 1e-6), 0, 2);
            }

            float3 FaceLight(float3 p, float3 n, bool outgoing)
            {
                float room = step(0, p.z);
                float3 t = saturate((p - float3(-4.153846, 0, lerp(-7.7,.49,room))) / float3(8.307692,4.2,7.21));
                float3 an = abs(n);
                float face;
                float2 uv;
                float3 rho = _Reflectance[2].rgb;
                if (an.y > max(an.x, an.z))
                {
                    face = n.y > 0 ? 2 : 3;
                    uv = t.xz;
                    rho = n.y > 0 ? _Reflectance[0].rgb : _Reflectance[1].rgb;
                }
                else if (an.z > an.x)
                {
                    face = n.z > 0 ? 4 : 5;
                    uv = t.xy;
                    if (abs(p.z) < .51 && abs(p.x) < 1.73 && p.y < 3.73)
                        rho = _Reflectance[3].rgb;
                }
                else
                {
                    face = n.x > 0 ? 0 : 1;
                    uv = t.zy;
                }
                uv = (float2(face,room) + clamp(uv,_PatchInset,1-_PatchInset)) / float2(6,24);
                float3 source[3] = { _Tungsten, _Daylight, _Sky };
                float3 sum = 0;
                [unroll] for (int k = 0; k < 3; ++k)
                {
                    float4 light = Transfer(uv, 2*k);
                    if (outgoing) sum += source[k] * (light.rgb + light.a);
                    else sum += source[k] * light.rgb * DirectionalWeight(n, Transfer(uv, 2*k + 6));
                }
                return outgoing ? rho*sum : sum;
            }

            // Test the two reveals and the actual moving edge of the leaf.
            float Portal(float3 a, float3 b, float softness)
            {
                if ((a.z < 0) == (b.z < 0)) return 1;
                float2 slope = (b.xy - a.xy) / (b.z - a.z);
                float2 at = a.xy - a.z*slope;
                float2 border = float2(1.73 - abs(at.x), 3.73 - at.y) - abs(slope)*.49;
                float gap = min(min(border.x,border.y), 3.58*_Door - 1.8 - at.x);
                return smoothstep(-softness,softness,gap) * saturate(20*_Door);
            }

            // Part of the window seen from p past the edges of the inner and the
            // outer face of the wall: low, high, near, far.
            float4 VisibleWindow(float3 p)
            {
                float depth = max(1e-3, p.x-_Beam.x);
                float f = p.x > _Beam.w ? min(.999,(_Beam.w-_Beam.x)/depth) : 0, g = (_Bars.w-_Beam.x)/depth;
                float4 at = p.yyzz, inner = (_Opening-f*at)/(1-f), outer = (_Opening-g*at)/(1-g);
                return float4(max(inner.x,outer.x), min(inner.y,outer.y), max(inner.z,outer.z), min(inner.w,outer.w));
            }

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
                    float visibility = Portal(p,w,.12);
                    float3 h = (l+v) * rsqrt(max(.00001,dot(l+v,l+v)));
                    float NoH = saturate(dot(n,h));
                    // Broaden the GGX lobe by the solid angle of one sample.
                    float width = min(1,a2 + solidAngle/(4*UNITY_PI));
                    float D = width / (UNITY_PI * Square(1+(width-1)*NoH*NoH));
                    float G = .5 / max(.0001,
                        NoL * sqrt(width + (1-width)*NoV*NoV) +
                        NoV * sqrt(width + (1-width)*NoL*NoL));
                    float3 F = lerp(spec.rgb,1,pow(1-saturate(dot(v,h)),5));
                    sum += (albedo/UNITY_PI + D*G*F) * (NoL * solidAngle * visibility);
                }
                return sum * _Sky;
            }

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
                float3 indirect = FaceLight(p,n,false);
                float3 result = diffuse.rgb * indirect;
                result += WindowReturn(p,n,-ray,diffuse.rgb,spec);
                float rough = 1 - spec.a;
                float f = pow(1-saturate(dot(-ray,n)),5);
                float3 fresnel = lerp(spec.rgb,max(spec.rgb,spec.a),f);
                float3 reflection = Reflection(p,reflect(ray,n));
                // As the reflection broadens it approaches the hemisphere average.
                // One mirror ray would turn the relief of the stone into speckles.
                reflection = lerp(reflection,indirect,smoothstep(.2,.65,rough));
                return (result + reflection * fresnel * (1-.7*rough*rough)) * diffuse.a;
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
                    float power = texCUBElod(_Distribution, float4(mul((float3x3)_LampSpace,p-_Lamp.xyz),0)).a;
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
                float occlusion = Contact(i.uv, i.ray, depth);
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
