#ifndef TWO_ROOMS_HAZE_INCLUDED
#define TWO_ROOMS_HAZE_INCLUDED

// Sample the same points in Metal preparation and the software fallback.
float TRHazeJitter(float2 pixelCenter, bool halfResolution)
{
    float2 noiseUV = pixelCenter + 5.588 * floor(frac(_Time.y * 7.5) * 8);
    float jitter = frac(52.982 * frac(dot(noiseUV, float2(.06711056,.00583715))));
    if (halfResolution)
    {
        // Each 4x4 footprint gets all 16 ray offsets. Permute the
        // Bayer ranks over time so a fixed grid cannot imprint on the beam.
        uint2 pixel = (uint2)pixelCenter;
        uint2 bits = uint2(pixel.x ^ pixel.y, pixel.y);
        uint rank = ((bits.x & 1u) << 3) | ((bits.y & 1u) << 2)
                  | (bits.x & 2u) | ((bits.y & 2u) >> 1);
        uint phase = (uint)(frac(_Time.y * 3.75) * 16);
        jitter = ((rank ^ ((phase * 11u) & 15u)) + jitter) / 16.0;
    }
    return jitter;
}
#endif
