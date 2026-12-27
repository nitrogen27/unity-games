#ifndef TWO_ROOMS_LIGHT_INCLUDED
#define TWO_ROOMS_LIGHT_INCLUDED

// Shared by the direct light, the air and (mirrored in TwoRoomsRadiosity.cs)
// the light transfer. Units: intensity is E/pi, for the lamp at one metre, so
// diffuse radiance is linear albedo * intensity * NoL.

// Half width and half height of the opal glass.
static const float2 LampSize = float2(.14,.20);

// Inverse square law for a source of finite size, closed smoothly at the range.
float LampFalloff(float r2, float invRange2)
{
    float t = r2 * invRange2;
    float window = saturate(1 - t*t);
    return window * window / (r2 + .04);
}

#endif
