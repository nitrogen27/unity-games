Shader "Hidden/Wolf/Two Rooms Light Scattering"
{
    Properties { [NoScaleOffset] _Transport ("Unit light response", 2D) = "black" {} }
    SubShader
    {
        Tags { "Queue" = "Transparent+40" "RenderType" = "Transparent" }
        Pass
        {
            Cull Off ZTest Always ZWrite Off
            // What the air leaves of the opaque picture, and the light on top.
            Blend One SrcAlpha
            ColorMask RGB
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ TWO_ROOMS_RAYS
            #include "UnityCG.cginc"
            #include "TwoRoomsTransfer.cginc"
            #include "TwoRoomsRays.cginc"

            #if defined(TWO_ROOMS_RAYS)
                Texture2D<float4> _RayShadow;
                int _TwoRoomsRayView; // 0 composite, 1 reflections, 2 diffuse, 3 shadow masks
            #endif

            // Shadow maps of the ceiling lamps, see TwoRoomsLampShadows.cs.
            #define LAMP_SHADOW 1
            static const int Search = 6, Samples = 8;
            TextureCubeArray<float> _LampShadows;
            float4 _LampDepth;      // far/(far-near), far*near/(far-near), texels
            SamplerState sampler_PointClamp;
            SamplerComparisonState sampler_LinearClampCompare;

            float MapSize() { return _LampDepth.z; }

            float Caster(float3 w, uint lamp)
            {
                float z = _LampShadows.SampleLevel(sampler_PointClamp, float4(w,lamp), 0);
                #if defined(UNITY_REVERSED_Z)
                    z = 1 - z;
                #endif
                return _LampDepth.y / max(1e-6, _LampDepth.x - z);
            }

            float Lit(float3 w, float distance, uint lamp)
            {
                float z = _LampDepth.x - _LampDepth.y/distance;
                #if defined(UNITY_REVERSED_Z)
                    z = 1 - z;
                #endif
                return _LampShadows.SampleCmpLevelZero(sampler_LinearClampCompare, float4(w,lamp), z);
            }
            #include "TwoRoomsLampLight.cginc"

            // Everything here is linear radiance. TwoRoomsFilm develops the sum.
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);

            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 ray : TEXCOORD1;
            };

            Varyings Vert(uint id : SV_VertexID)
            {
                Varyings o;
                float2 ndc = float2((id << 1) & 2, id & 2) * 2 - 1;
                o.position = float4(ndc, UNITY_NEAR_CLIP_VALUE, 1);
                o.uv = ComputeScreenPos(o.position).xy;
                float2 xy = (ndc + float2(UNITY_MATRIX_P._m02, UNITY_MATRIX_P._m12)) /
                            float2(UNITY_MATRIX_P._m00, UNITY_MATRIX_P._m11);
                o.ray = mul((float3x3)UNITY_MATRIX_I_V, float3(xy, -1));
                return o;
            }

            sampler2D _CameraGBufferTexture0, _CameraGBufferTexture1, _CameraGBufferTexture2;

            // Integrate the visible window once for both the diffuse and the
            // specular response. The form factor uses the uncovered area of
            // the aperture, in the same units as the diffuse transport bake.
            float3 WindowReturn(float3 p, float3 n, float3 glossy, float3 v, float3 albedo, float4 spec)
            {
                if (Separated(Interior(p),1)) return 0;
                float4 window = VisibleWindow(p);
                if (Interior(p) != 1)
                {
                    // Only a strip of the other rooms sees it through the door.
                    float2 x = p.x + (_Beam.x-p.x) * (WindowDoorZ-p.z) / (window.zw-p.z);
                    if (p.z >= WindowDoorZ || max(x.x,x.y) < -DoorHalf || min(x.x,x.y) > DoorHalf) return 0;
                }
                float2 size = max(0, window.yw - window.xz);
                float area = size.x * size.y * (1 - 16*_Bars.z / (_Opening.w-_Opening.z)) / 8;
                float NoV = max(.001, dot(glossy,v));
                float a2 = max(.004, Square(Square(1-spec.a)));
                float3 sum = 0;
                [unroll] for (int k = 0; k < 8; ++k)
                {
                    float2 uv = (float2(k%2, k/2) + .5) / float2(2,4);
                    float3 w = float3(_Beam.x, window.xz + uv*size);
                    float3 delta = w-p;
                    float r2 = max(.0001,dot(delta,delta));
                    float3 l = delta * rsqrt(r2);
                    float NoL = saturate(dot(glossy,l));
                    float solidAngle = area * saturate(-l.x) / (r2 + area/UNITY_PI);
                    #if defined(TWO_ROOMS_RAYS)
                        const float visibility = 1;
                    #else
                        float visibility = Portal(p,w,.12);
                    #endif
                    float3 h = (l+v) * rsqrt(max(.00001,dot(l+v,l+v)));
                    float NoH = saturate(dot(glossy,h));
                    // Broaden the GGX lobe by the solid angle of one sample.
                    float width = min(1,a2 + solidAngle/(4*UNITY_PI));
                    float D = width / (UNITY_PI * Square(1+(width-1)*NoH*NoH));
                    float G = .5 / max(.0001,
                        NoL * sqrt(width + (1-width)*NoV*NoV) +
                        NoV * sqrt(width + (1-width)*NoL*NoL));
                    float3 F = lerp(spec.rgb,1,pow(1-saturate(dot(v,h)),5));
                    #if defined(TWO_ROOMS_RAYS)
                        // The mirror rays see the window itself in smooth surfaces.
                        F *= smoothstep(.15,.4,1-spec.a) * _TwoRoomsRaySettings.x;
                    #endif
                    sum += (albedo/UNITY_PI * saturate(dot(n,l)) + D*G*F * NoL) * (solidAngle * visibility);
                }
                return sum * _Sky;
            }

            #if defined(TWO_ROOMS_RAYS)

            // Light gathered by TwoRoomsRayTracing.compute: the diffuse light once
            // per 2x2 pixels, the reflections for every pixel.
            Texture2D<uint2> _RayPlanes;
            Texture2D<float4> _RayLight, _RayMoment, _RayMirror;

            // Bilinear, but only from pixels in the plane of this surface.
            void Collected(int2 px, out float3 plane, out float4 light, out float3 moment)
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
                if (share <= 0 || reflect(ray,n).x > 4*a || (Separated(Interior(p),1))) return 0;
                for (uint k = 0; k < Steps; ++k)
                {
                    float3 h = Facet(-ray,n,a,Sequence(px,Steps*_RayFrame+k,7)), d = reflect(ray,h);
                    if (dot(d,plane) <= 0) continue;
                    // Every direction stands for its share of the lobe.
                    float spread = min(.5,rsqrt(UNITY_PI*Steps*Density(n,-ray,h,a))), ahead, open = WindowAhead(p,d,spread,ahead);
                    if (open > 0) sum += Shafts(p,d) ? open*Transmission(p,p+d*ahead,ahead) : open;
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
                float3 end = p, normal = 0;
                int room = Interior(p);
                // A straight ray can visit at most three boxes: an arm, the
                // stem and one room, or both rooms via the stem.
                [loop] for (int visit = 0; visit < 3; ++visit)
                {
                    float3 low, high;
                    InteriorBounds(room,low,high);
                    float3 t = (lerp(low,high,step(0,d))-p)*inv;
                    float hit = max(0,min(t.x,min(t.y,t.z)));
                    end = p+d*hit;
                    if (t.x <= min(t.y,t.z))
                    {
                        normal = float3(-side.x,0,0);
                        if (abs(end.x-ForkX) > .002 || end.z <= WallHalf || end.z >= WindowDoorZ-WallHalf) break;
                        room = room == 2 ? 3 : 2;
                    }
                    else if (t.y <= t.z)
                    {
                        normal = float3(0,-side.y,0);
                        break;
                    }
                    else
                    {
                        normal = float3(0,0,-side.z);
                        if (room == 3 || (room == 0 && d.z < 0) || (room == 1 && d.z > 0)) break;
                        bool entry = end.z < 1;
                        float z = entry ? 0 : WindowDoorZ;
                        float shift = entry ? _TwoRoomsDoors.x : _TwoRoomsDoors.y;
                        if (DoorGap(p,p+d*40,z,shift) <= 0) break;
                        room = room == 2 ? (entry ? 0 : 1) : 2;
                    }
                }
                float3 reflected = Returned(end,normal);
                // A reflected ray can see scattered daylight only up to the
                // first solid surface, including the moving leaf.
                if (p.y < .034 && d.y > 0)
                {
                    float distance = length(end-p);
                    reflected = reflected * Transmission(p,end,distance) + ShaftRadiance(p,d,distance,12);
                }
                return reflected;
            }

            #endif

            // Direct light of the ceiling lamps.
            float3 Lamps(float3 p, float3 n, float3 v, float3 albedo, float4 spec, float grain, out float visibility)
            {
                visibility = 0;
                if (Separated(Interior(p),2)) return 0;
                float3 sum = 0;
                float2 size = DomeSize;
                #if defined(TWO_ROOMS_RAYS)
                    size *= _TwoRoomsRaySettings.z;
                #endif
                float weight = 0;
                [loop] for (uint j = 0; j < (uint)PendantCount; ++j)
                {
                    if (!any(_PendantPower[j].rgb > 0)) continue;
                    float3 vec = p - _Pendants[j].xyz;
                    float r2 = max(1e-4,dot(vec,vec)), dist = sqrt(r2);
                    float3 l = -vec/dist;
                    float light = LampFalloff(r2,_Pendants[j].w) * DomeIrradiance(l.y,dist);
                    if (light <= 0 || dot(n,l) <= -.2) continue;
                    light *= Portal(p,_Pendants[j].xyz,.025);
                    if (light <= 0) continue;
                    float mask = LampShadow(vec, dist, n, grain, size, 2.8, j);
                    visibility += light * mask;
                    weight += light;
                    light *= mask;
                    if (light <= 0) continue;
                    // Half the glass: its mean point, not its edge, matches the
                    // reflection integrated over the whole dome. Flush lamps graze the
                    // ceiling, where the edge of the glass has a far larger cosine
                    // than its centre.
                    float energy;
                    float3 s = SphereHighlight(vec, dist, n, v, 1-spec.a, .5*DomeSize.x, energy);
                    sum += _PendantPower[j].rgb * (light * Reflected(albedo, spec.rgb, 1-spec.a, n, v, l, s, saturate(dot(n,l)), energy));
                }
                visibility /= max(1e-6, weight);
                return sum;
            }

            float3 Bounce(float2 uv, float3 p, float3 ray, float4 diffuse, float4 spec, float3 n)
            {
                float rough = 1 - spec.a;
                #if defined(TWO_ROOMS_RAYS)
                    float3 plane, moment;
                    float4 light, mirror = _RayMirror[uv*_ScreenParams.xy];
                    Collected(uv*_ScreenParams.xy, plane, light, moment);
                    // The relief turns the surface towards or away from that light.
                    float3 even = light.rgb * clamp(dot(n,moment) / max(1e-6,dot(plane,moment)), 0, 2);
                    float wall = WallFootprint(plane,spec.a);
                    float3 glossy = ReflectionNormal(plane,n,wall);
                    rough = RayRoughness(spec.a);
                    // Integrate the broad reflection of the window deterministically
                    // on stone. Use the same split in both terms to conserve energy.
                    float windowRough = max(rough,.4*wall);
                    spec.a = 1-windowRough;
                    diffuse.rgb *= _TwoRoomsRaySettings.y;
                    float3 window = WindowReturn(p,n,glossy,-ray,diffuse.rgb,spec) * light.a;
                    mirror.rgb = lerp(even,mirror.rgb,saturate(2*mirror.a)*smoothstep(.65,.45,rough)) + MirroredSky(uv*_ScreenParams.xy,p,plane,glossy,ray,windowRough) * saturate(8*light.a);
                    float3 reflection = mirror.rgb*EvenReflectance(spec.rgb,rough,saturate(dot(-ray,glossy)));
                    return (diffuse.rgb*even + window + reflection*_TwoRoomsRaySettings.x) * diffuse.a;
                #else
                float3 indirect = Gathered(p,n);
                float3 result = diffuse.rgb * indirect;
                result += WindowReturn(p,n,n,-ray,diffuse.rgb,spec);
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
            // The TAA averages their places over the frames.
            float3 LampScatter(float3 eye, float3 ray, float end, float grain)
            {
                const int Steps = 3;
                if (Separated(Interior(eye),0)) return 0;
                float3 toLamp = _Lamp.xyz - eye;
                float nearest = dot(toLamp,ray);
                float height = sqrt(max(1e-4, dot(toLamp,toLamp) - nearest*nearest));
                float first = atan2(-nearest,height), last = atan2(end-nearest,height);
                float sum = 0;
                [unroll] for (int k = 0; k < Steps; ++k)
                {
                    float s, c;
                    sincos(lerp(first,last,(k+grain)/Steps), s, c);
                    float r = height/c, t = nearest + r*s;
                    float3 p = eye + ray*t;
                    float power = Distribution(p-_Lamp.xyz);
                    float depth = OpticalDepth(eye,p,t) + OpticalDepth(p,_Lamp.xyz,r);
                    sum += Extinction(p) * Phase(-s) * power * exp(-depth) *
                        r*r * LampFalloff(r*r,1/Square(_Lamp.w)) * Portal(p,_Lamp.xyz,.12);
                }
                return _Tungsten * (.25 * sum * (last-first) / (Steps*height));
            }

            float Arctan(float x)
            {
                float a = abs(x), b = min(a,1/max(a,1e-6)), c = b/(1+.28*b*b);
                return sign(x) * (a > 1 ? 1.5707963-c : c);
            }

            // Clip the integral to the real range of the bowl and the visible
            // segment. Angular steps resolve the rapid falloff near the glass.
            // The haze is a few percent of the light: every pixel follows one lamp
            // in a frame, chosen by its share, and the TAA averages all of them.
            float3 PendantScatter(float3 eye, float3 ray, float end, float2 grain)
            {
                if (Separated(Interior(eye),2)) return 0;
                float height = 1, along = 0, lo = 0, hi = 0, share = 0, total = 0;
                uint lamp = 0;
                [loop] for (uint j=0; j<(uint)PendantCount; ++j)
                {
                    float3 to = _Pendants[j].xyz-eye;
                    float t = dot(to,ray), h2 = max(.01,dot(to,to)-t*t), chord = sqrt(max(0,1/_Pendants[j].w-h2));
                    float from = max(-t,-chord), upto = min(end-t,chord), h = sqrt(h2);
                    float weight = dot(_PendantPower[j].rgb,1) * (Arctan(upto/h)-Arctan(from/h)) / h;
                    if (upto <= from || weight <= 0) continue;
                    total += weight;
                    if (grain.x*total < weight)
                    {
                        grain.x *= total/weight;
                        lamp = j; share = weight;
                        height = h; along = t; lo = from; hi = upto;
                    }
                    else grain.x = (grain.x*total-weight) / (total-weight);
                }
                if (share <= 0) return 0;

                const int Steps = 2;
                float4 source = _Pendants[lamp];
                int from = Interior(eye), toRoom = Interior(eye+ray*end);
                float first = atan2(lo,height), width = (atan2(hi,height)-first)/Steps;
                // Weight the split sample by its angular span on each side
                // of the door. A single density lookup creates visible rings.
                float2 split = 0;
                if (from != toRoom && (from < 2 || toRoom < 2))
                {
                    float2 crossing = (float2(0,WindowDoorZ)-eye.z) / (abs(ray.z)<1e-5 ? 1e-5 : ray.z);
                    split = (atan2(crossing-along,float2(height,height))-first)/max(width,1e-6);
                }
                float energy = 0;
                [loop] for (int k=0; k<Steps; ++k)
                {
                    float sn,cs;
                    sincos(first+(k+grain.y)*width,sn,cs);
                    float r = height/cs, t = along+r*sn;
                    float3 p = eye+t*ray;
                    float form = PendantProfile((source.y-p.y)/r) * smoothstep(DomeSize.y,DomeSize.x,r);
                    float depth = OpticalDepth(eye,p,t)+OpticalDepth(p,source.xyz,r);
                    float2 beforeDoor = saturate(split-k);
                    float2 fraction = lerp(float2(toRoom == 0, toRoom == 1),
                                           float2(from == 0, from == 1), beforeDoor);
                    float density = _Dust.z + dot(fraction,_Dust.xy-_Dust.z);
                    energy += density*Phase(-sn)*exp(-depth)*form*
                        r*r*LampFalloff(r*r,source.w)*Portal(p,source.xyz,.12);
                }
                return _PendantPower[lamp].rgb * (.25*energy*width/height * total/share);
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
                float end = depth * len;
                #if defined(TWO_ROOMS_RAYS)
                    const float occlusion = 0;
                #else
                    float occlusion = Contact(i.uv, i.ray, depth);
                #endif
                float3 eye = _WorldSpaceCameraPos;
                float3 p = eye + ray*end;
                float grain = Grain(i.position.xy), opaque = 1;
                float3 surface;
                // A wall at the far end of the T can be over 30 m away. Only a
                // clear depth sample through the real window can see the sky.
                if (depth >= _ProjectionParams.z*.9999)
                {
                    #if defined(TWO_ROOMS_RAYS)
                        if (_TwoRoomsRayView != 0) return 0;
                    #endif
                    end = (eye.x-_Beam.x)/max(.0001,-ray.x);
                    p = eye + ray*end;
                    bool throughWindow = ray.x < 0 && end > 0 && all(p.yz >= _Opening.xz) && all(p.yz <= _Opening.yw);
                    if (!throughWindow || Portal(eye,p,.001) <= 0) return 0;
                    surface = _Sky;
                    opaque = 0;
                }
                else
                {
                    // Seal the clearance at the bottom and top of each sliding
                    // leaf, including a subpixel view through the door tracks.
                    if (Separated(Interior(eye),Interior(p))) return 0;
                    float4 diffuse = tex2D(_CameraGBufferTexture0,i.uv);
                    float4 spec = tex2D(_CameraGBufferTexture1,i.uv);
                    float3 n = normalize(tex2D(_CameraGBufferTexture2,i.uv).rgb*2-1);
                    #if defined(UNITY_COLORSPACE_GAMMA)
                        // The deferred buffers contain display-space material colours
                        // in this project. Multiply reflected flux by linear albedo.
                        diffuse.rgb = GammaToLinearSpace(diffuse.rgb / (1 - unity_ColorSpaceDielectricSpec.r)) * .96;
                        spec.rgb = GammaToLinearSpace(spec.rgb);
                    #endif
                    // Alpha zero replaces the deferred buffer in an isolated view.
                    #if defined(TWO_ROOMS_RAYS)
                        if (_TwoRoomsRayView == 1 || _TwoRoomsRayView == 2)
                            return float4(Bounce(i.uv,p,ray,diffuse,spec,n),0);
                    #endif
                    float visibility;
                    surface = Lamps(p,n,-ray,diffuse.rgb,spec,grain,visibility);
                    #if defined(TWO_ROOMS_RAYS)
                        if (_TwoRoomsRayView == 3)
                        {
                            float2 masks = _RayShadow[uint2(i.position.xy)].xy;
                            float lit = Interior(p) == 0 ? masks.x : Interior(p) == 1 ? masks.y : visibility;
                            return float4(lit.xxx,0);
                        }
                    #endif
                    surface += Bounce(i.uv,p,ray,diffuse,spec,n) * (1-occlusion);
                }

                float clear = Transmission(eye,eye+ray*end,end);
                float3 rgb = surface * clear;
                rgb += ShaftRadiance(eye,ray,end,36) + LampScatter(eye,ray,end,grain) + PendantScatter(eye,ray,end,float2(grain,Grain(i.position.yx+31)));
                return float4(rgb, opaque*clear);
            }
            ENDCG
        }

        // The bounced light of all sources, see _RoomLight.
        Pass
        {
            Name "ROOM LIGHT"
            Tags { "LightMode" = "TwoRoomsRoomLight" }
            Cull Off ZTest Always ZWrite Off
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"
            #include "TwoRoomsTransfer.cginc"
            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
            };
            Varyings Vert(uint id : SV_VertexID)
            {
                Varyings o;
                o.uv = float2((id << 1) & 2, id & 2);
                o.position = float4(o.uv*2-1, UNITY_NEAR_CLIP_VALUE, 1);
                #if UNITY_UV_STARTS_AT_TOP
                    o.uv.y = 1-o.uv.y;
                #endif
                return o;
            }
            float4 Frag(Varyings i) : SV_Target { return RoomLight(i.uv); }
            ENDCG
        }

        // Depth seen from a lamp, only for TwoRoomsLampShadows.cs.
        Pass
        {
            Name "LAMP DEPTH"
            Tags { "LightMode" = "TwoRoomsLampDepth" }
            ColorMask 0
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"
            float4 Vert(float4 vertex : POSITION) : SV_POSITION { return UnityObjectToClipPos(vertex); }
            float4 Frag() : SV_Target { return 0; }
            ENDCG
        }
    }
    Fallback Off
}
