#ifndef TWO_ROOMS_TRANSFER_INCLUDED
#define TWO_ROOMS_TRANSFER_INCLUDED

#if defined(SHADER_STAGE_COMPUTE)
// Early returns count as "potentially uninitialized" for the compiler.
#pragma warning (disable : 4000)
#endif

#include "TwoRoomsLight.cginc"

// The solved light transfer, the air and the openings of both rooms and the T corridor.
// Shared by TwoRoomsLightScattering.shader and TwoRoomsRayTracing.compute,
// the values come from TwoRoomsLightScattering.cs.
float4 _Beam, _Window, _Bars, _Opening;
float4 _Lamp;
// Ordered like TwoRoomsLightScattering.pendants and the baked response layers.
static const int PendantCount = 5, Sources = 3 + PendantCount;
float4 _Pendants[5];     // centre and squared inverse range
float4 _PendantPower[5];
float4x4 _LampSpace;
TextureCube<float4> _Distribution;
float3 _Tungsten, _Daylight, _Sky;
float3 _Dust; // entry, window room, corridor
float _PatchInset;
// Mean reflectance of floor, ceiling, wall and door.
float4 _Reflectance[4];
SamplerState sampler_LinearClamp;

float Square(float x) { return x * x; }

// The crossbar continues behind both rooms, in its own air volume.
float Extinction(float3 p)
{
    int room = Interior(p);
    return room == 0 ? _Dust.x : (room == 1 ? _Dust.y : _Dust.z);
}

// Henyey-Greenstein relative to isotropic scattering. The cosine is
// between the travelling light and the direction to the eye.
float Phase(float cosine)
{
    const float g = .6;
    float r = rsqrt(1 + g*g - 2*g*cosine);
    return (1-g*g) * r*r*r;
}

float OpticalDepth(float3 a, float3 b, float distance)
{
    // A visible segment crosses each door plane at most once.
    int first = Interior(a), last = Interior(b);
    float2 depths = float2(-min(a.z,b.z), max(a.z,b.z)-WindowDoorZ);
    float2 fraction = saturate(depths / max(abs(b.z-a.z),1e-5));
    if (first != 0 && last != 0) fraction.x = 0;
    if (first != 1 && last != 1) fraction.y = 0;
    return distance * (_Dust.z + dot(fraction, _Dust.xy - _Dust.z));
}

float Transmission(float3 a, float3 b, float distance) { return exp(-OpticalDepth(a,b,distance)); }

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
    if (Separated(Interior(eye),1)) return 0;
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
        float3 worldSample = eye + t*ray;
        // The beam is clipped to the window room; its fringe cannot continue
        // through a partition into the corridor or through the far wall.
        if (Interior(worldSample) != 1) continue;
        float lightPath = distance * length(float3(1,_Beam.yz));
        density += lit * gap * dust * Transmission(eye,worldSample,t) * exp(-_Dust.y*lightPath);
    }
    // The dust is neutral, so the beam keeps the colour of the sun.
    float phase = Phase(-dot(normalize(float3(1,_Beam.yz)),ray));
    return _Daylight * (.25 * phase * _Dust.y * density * segment);
}

// Angular distribution of the lamp, w from the bulb.
float Distribution(float3 w) { return _Distribution.SampleLevel(sampler_LinearClamp, mul((float3x3)_LampSpace,w), 0).a; }

// Four states per source: closed, entry open, window open, both open.
// Interpolate energy by the clear width between each leaf and its jamb.
Texture2D<float4> _Transport;

float4 Transfer(float2 uv, int layer)
{
    float2 open = saturate((_TwoRoomsDoors - (1.8-DoorHalf))/(2*DoorHalf));
    float2 stepUV = float2(0,1.0/(8*Sources));
    uv += stepUV*layer;
    // Outside the short sliding interval only one of the four solves is needed.
    bool moving = any(open != floor(open));
    float2 at = moving ? uv : uv + stepUV*(open.x+2*open.y);
    float4 value = _Transport.SampleLevel(sampler_LinearClamp,at,0);
    [branch] if (moving)
    {
        float4 b = _Transport.SampleLevel(sampler_LinearClamp,uv+stepUV,0);
        float4 c = _Transport.SampleLevel(sampler_LinearClamp,uv+2*stepUV,0);
        float4 d = _Transport.SampleLevel(sampler_LinearClamp,uv+3*stepUV,0);
        value = lerp(lerp(value,b,open.x),lerp(c,d,open.x),open.y);
    }
    return value;
}

// Texel of the patch at p on the face that n points away from, and the mean
// reflectance there.
float2 Patch(float3 p, float3 n, out float3 rho)
{
    int room = Interior(p);
    float3 low, high;
    InteriorBounds(room,low,high);
    float3 t = saturate((p-low)/(high-low));
    float3 an = abs(n);
    float face;
    float2 uv;
    rho = _Reflectance[2].rgb;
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
        if (min(abs(p.z),abs(p.z-WindowDoorZ)) < .51 && abs(p.x) < 1.73 && p.y < 3.73)
            rho = _Reflectance[3].rgb;
    }
    else
    {
        face = n.x > 0 ? 0 : 1;
        uv = t.zy;
    }
    return (float2(face,room) + clamp(uv,_PatchInset,1-_PatchInset)) / float2(6,32*Sources);
}

// The bounced light of all sources at their present power and door positions, a
// column for each face and a row for each room like _Transport. Summed up once
// for all pixels by the pass ROOM LIGHT of TwoRoomsLightScattering.shader.
// First three blocks: red, green and blue irradiance over pi as vectors, a surface
// receives their part along its normal. Last block: with the direct light, for
// what a mirror sees.
Texture2D<float4> _RoomLight;

float4 RoomLight(float2 at)
{
    int block = (int)(at.x*4), room = (int)(at.y*4);
    at = float2(frac(at.x*4), at.y/(8*Sources));
    float4 sum = 0;
    for (int k = 0; k < Sources; ++k)
    {
        if (Separated(room, k == 0 ? 0 : (k < 3 ? 1 : 2))) continue;
        float3 power = k == 0 ? _Tungsten : (k == 1 ? _Daylight : (k == 2 ? _Sky : _PendantPower[max(k-3,0)].rgb));
        float4 light = Transfer(at, 4*k), moment = Transfer(at, 4*k + 4*Sources);
        // Relative to the geometric face, so a smooth surface reproduces the
        // irradiance of the radiosity solve.
        if (block == 3) sum.rgb += power * (light.rgb + light.a);
        else sum.xyz += power[block] * light[block] * moment.xyz / max(moment.w,1e-6);
    }
    return sum;
}

// Irradiance over pi on the relief n of a surface.
float3 Gathered(float3 p, float3 n)
{
    float3 rho, a = abs(n), face = step(a.yzx,a) * step(a.zxy,a) * n, light;
    float2 at = Patch(p,n,rho) * float2(.25,8*Sources);
    [unroll] for (int k = 0; k < 3; ++k)
    {
        float3 v = _RoomLight.SampleLevel(sampler_LinearClamp, at + float2(.25*k,0), 0).xyz;
        light[k] = clamp(dot(n,v), 0, 2*dot(sign(face),v));
    }
    return light;
}

// Radiance that leaves a wall towards a mirror.
float3 Returned(float3 p, float3 n)
{
    float3 rho;
    float2 at = Patch(p,n,rho) * float2(.25,8*Sources);
    return rho * _RoomLight.SampleLevel(sampler_LinearClamp, at + float2(.75,0), 0).rgb;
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

#endif
