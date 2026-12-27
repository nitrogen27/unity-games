#ifndef TWO_ROOMS_TRANSFER_INCLUDED
#define TWO_ROOMS_TRANSFER_INCLUDED

#if defined(SHADER_STAGE_COMPUTE)
// Early returns count as "potentially uninitialized" for the compiler.
#pragma warning (disable : 4000)
#endif

#include "TwoRoomsLight.cginc"

// The solved light transfer, the air and the openings of the two rooms.
// Shared by TwoRoomsLightScattering.shader and TwoRoomsRayTracing.compute,
// the values come from TwoRoomsLightScattering.cs.
float4 _Beam, _Window, _Bars, _Opening;
float4 _Lamp;
float4x4 _LampSpace;
TextureCube<float4> _Distribution;
float3 _Tungsten, _Daylight, _Sky;
float2 _Dust;
float _PatchInset, _Door;
// Mean reflectance of floor, ceiling, wall and door.
float4 _Reflectance[4];
SamplerState sampler_LinearClamp;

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

// Angular distribution of the lamp, w from the bulb.
float Distribution(float3 w) { return _Distribution.SampleLevel(sampler_LinearClamp, mul((float3x3)_LampSpace,w), 0).a; }

// Six faces per interior, two door states for the lamp, the sun and
// the sky. RGB stores irradiance after reflection, A stores direct
// irradiance for glossy rays. Six more layers store the moments.
Texture2D<float4> _Transport;

float4 Transfer(float2 uv, int layer)
{
    uv.y += layer / 12.0;
    return lerp(_Transport.SampleLevel(sampler_LinearClamp,uv,0),
        _Transport.SampleLevel(sampler_LinearClamp,uv + float2(0,1/12.0),0),_Door);
}

float DirectionalWeight(float3 n, float4 moment)
{
    // Normalize against the geometric face, so a smooth surface
    // reproduces the integrated irradiance from the radiosity solve.
    return clamp(dot(n, moment.xyz) / max(moment.w, 1e-6), 0, 2);
}

// Texel of the patch at p on the face that n points away from, and the mean
// reflectance there.
float2 Patch(float3 p, float3 n, out float3 rho)
{
    float room = step(0, p.z);
    float3 t = saturate((p - float3(-4.153846, 0, lerp(-7.7,.49,room))) / float3(8.307692,4.2,7.21));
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
        if (abs(p.z) < .51 && abs(p.x) < 1.73 && p.y < 3.73)
            rho = _Reflectance[3].rgb;
    }
    else
    {
        face = n.x > 0 ? 0 : 1;
        uv = t.zy;
    }
    return (float2(face,room) + clamp(uv,_PatchInset,1-_PatchInset)) / float2(6,24);
}

float3 FaceLight(float3 p, float3 n, bool outgoing)
{
    float3 rho;
    float2 uv = Patch(p, n, rho);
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

#endif
