#ifndef TWO_ROOMS_HAZE_INCLUDED
#define TWO_ROOMS_HAZE_INCLUDED

// Sample the same points in Metal preparation and the software fallback.
float TRHazeJitter(float2 pixelCenter, bool halfResolution)
{
    float2 noiseUV = pixelCenter;
    float jitter = frac(52.982 * frac(dot(noiseUV, float2(.06711056,.00583715))));
    if (halfResolution)
    {
        // Cover all 16 strata without moving the noise through stationary beams.
        uint2 pixel = (uint2)pixelCenter;
        uint2 bits = uint2(pixel.x ^ pixel.y, pixel.y);
        uint rank = ((bits.x & 1u) << 3) | ((bits.y & 1u) << 2)
                  | (bits.x & 2u) | ((bits.y & 2u) >> 1);
        jitter = (rank + jitter) / 16.0;
    }
    return jitter;
}
#endif
