#ifndef BASTION_NOISE_INCLUDED
#define BASTION_NOISE_INCLUDED

float BastionHash(float3 p)
{
    p = frac(p * .3183099 + float3(.71, .113, .419));
    p *= 17;
    return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
}

// Smooth value noise, 0 to 1.
float BastionNoise(float3 x)
{
    float3 i = floor(x), f = frac(x);
    f = f * f * (3 - 2 * f);
    return lerp(
        lerp(lerp(BastionHash(i), BastionHash(i + float3(1, 0, 0)), f.x),
             lerp(BastionHash(i + float3(0, 1, 0)), BastionHash(i + float3(1, 1, 0)), f.x), f.y),
        lerp(lerp(BastionHash(i + float3(0, 0, 1)), BastionHash(i + float3(1, 0, 1)), f.x),
             lerp(BastionHash(i + float3(0, 1, 1)), BastionHash(i + float3(1, 1, 1)), f.x), f.y), f.z);
}

#endif
