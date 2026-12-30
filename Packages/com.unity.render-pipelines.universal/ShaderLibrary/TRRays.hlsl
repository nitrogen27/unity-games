#ifndef TR_RAYS_INCLUDED
#define TR_RAYS_INCLUDED

// Metal visibility for the depth prepass surface. Keep software ray queries
// for missing receivers, other cameras and unsupported GPUs.
struct TRNode { float4 lo; float4 hi; };        // lo.w = first child or triangle, hi.w = triangle count
struct TRTri { float4 v0; float4 e1; float4 e2; };

StructuredBuffer<TRNode> _TRNodes;
StructuredBuffer<TRTri> _TRTris;
float4 _TRLights[64];                           // xyz position, w emitter radius
// Parts that move (door leaves) have their own tree and are tested in their own space.
float4x4 _TRInstanceToLocal[8];
float4 _TRInstanceRoot[8];                      // x = root node, y = 1 while it blocks
float _TRInstanceCount;
float _TRLightCount;
float _TRRayShadows;                            // 0 = URP shadow maps, 1 = rays
float _TRRaySamples;                            // rays per light
float _TRSunSteps;                              // haze: tests along the view ray, 0 = as with maps
static float3 _TRNormal = float3(0, 0, 0);      // surface normal; stays zero in the haze

#if defined(SHADER_API_METAL)
// Four bits per light: how much of it this pixel sees, filled in by the Resolve
// kernel of TwoRoomsDirect.compute, six lights per channel. _TRVis0 has the sun,
// lamps 1..17 and the surface distance in w; _TRVis1 and _TRVis2 have 24 more each.
TEXTURE2D_FLOAT(_TRVis0);
TEXTURE2D_FLOAT(_TRVis1);
TEXTURE2D_FLOAT(_TRVis2);
float4 _TRMetalParams; // width, height, additional light count, sun enabled
#endif

// -1 asks the caller to trace its original ray. Depth guards layers at silhouettes
// and transparent surfaces that are absent from the opaque depth prepass.
float TRMetalVisibility(float3 positionWS, uint slot)
{
#if defined(SHADER_API_METAL)
    if (_TRMetalParams.x > 0 && dot(_TRNormal, _TRNormal) > .25 &&
        (slot == 0 ? _TRMetalParams.w > 0 : slot <= (uint)_TRMetalParams.z))
    {
        float2 uv = ComputeNormalizedDeviceCoordinatesWithZ(positionWS, UNITY_MATRIX_VP).xy;
        uint2 pixel = min((uint2)(saturate(uv) * _TRMetalParams.xy), (uint2)_TRMetalParams.xy - 1u);
        float4 mask = LOAD_TEXTURE2D(_TRVis0, pixel);
        float distanceWS = length(positionWS - _WorldSpaceCameraPos);
        if (mask.w > 0 && abs(mask.w - distanceWS) < max(.002, distanceWS * .0005))
        {
            if (slot >= 18u)
            {
                if (slot < 42u) mask = LOAD_TEXTURE2D(_TRVis1, pixel);
                else mask = LOAD_TEXTURE2D(_TRVis2, pixel);
                slot = (slot - 18u) % 24u;
            }
            return (((uint)mask[slot / 6u] >> (slot % 6u * 4u)) & 15u) / 15.0;
        }
    }
#endif
    return -1;
}

bool TRHitBox(float4 lo, float4 hi, float3 origin, float3 inverse, float tMax, out float tNear)
{
    float3 a = (lo.xyz - origin) * inverse;
    float3 b = (hi.xyz - origin) * inverse;
    float3 mn = min(a, b), mx = max(a, b);
    tNear = max(max(mn.x, mn.y), max(mn.z, 0));
    return tNear <= min(min(mx.x, mx.y), min(mx.z, tMax));
}

bool TRHitTriangle(TRTri tri, float3 origin, float3 direction, float tMax)
{
    float3 p = cross(direction, tri.e2.xyz);
    float det = dot(tri.e1.xyz, p);
    if (abs(det) < 1e-10) return false;
    float inverse = rcp(det);
    float3 s = origin - tri.v0.xyz;
    float u = dot(s, p) * inverse;
    if (u < -1e-4 || u > 1.0001) return false;
    float3 q = cross(s, tri.e1.xyz);
    float v = dot(direction, q) * inverse;
    if (v < -1e-4 || u + v > 1.0001) return false;
    float t = dot(tri.e2.xyz, q) * inverse;
    return t > 0.001 && t < tMax;
}

// True at the first triangle of one tree found within tMax along the ray.
bool TRTraverse(uint root, float3 origin, float3 direction, float tMax)
{
    float3 inverse = rcp((step(0, direction) * 2 - 1) * max(abs(direction), 1e-8));
    float t0, t1;
    if (!TRHitBox(_TRNodes[root].lo, _TRNodes[root].hi, origin, inverse, tMax, t0)) return false;
    uint stack[32];
    uint top = 0, index = root;
    [loop] for (int i = 0; i < 1024; ++i)
    {
        uint first = asuint(_TRNodes[index].lo.w);
        uint count = asuint(_TRNodes[index].hi.w);
        if (count > 0)
        {
            [loop] for (uint k = 0; k < count; ++k)
                if (TRHitTriangle(_TRTris[first + k], origin, direction, tMax)) return true;
            if (top == 0) return false;
            index = stack[--top];
        }
        else
        {
            bool h0 = TRHitBox(_TRNodes[first].lo, _TRNodes[first].hi, origin, inverse, tMax, t0);
            bool h1 = TRHitBox(_TRNodes[first + 1].lo, _TRNodes[first + 1].hi, origin, inverse, tMax, t1);
            if (h0 && h1)
            {
                uint closer = t0 <= t1 ? first : first + 1;
                stack[top++] = first + first + 1 - closer;
                index = closer;
            }
            else if (h0) index = first;
            else if (h1) index = first + 1;
            else if (top == 0) return false;
            else index = stack[--top];
        }
    }
    return false;
}

// 1 when nothing lies within tMax along the ray.
float TRTrace(float3 origin, float3 direction, float tMax)
{
    if (TRTraverse(0, origin, direction, tMax)) return 0;
    [loop] for (uint n = 0; n < (uint)_TRInstanceCount; ++n)
    {
        if (_TRInstanceRoot[n].y < 0.5) continue;
        float3 o = mul(_TRInstanceToLocal[n], float4(origin, 1)).xyz;
        float3 d = mul((float3x3)_TRInstanceToLocal[n], direction);
        if (TRTraverse((uint)_TRInstanceRoot[n].x, o, d, tMax)) return 0;
    }
    return 1;
}

float TRLightRadius(float3 position)
{
    [loop] for (uint i = 0; i < (uint)_TRLightCount; ++i)
    {
        float3 d = _TRLights[i].xyz - position;
        if (dot(d, d) < 1e-4) return _TRLights[i].w;
    }
    return 0.1;
}

// A fixed pattern per world position, so a still frame stays still.
float3 TRJitter(float3 p, int s)
{
    float3 k = float3(dot(p, float3(127.1, 311.7, 74.7)), dot(p, float3(269.5, 183.3, 246.1)),
                      dot(p, float3(113.5, 271.9, 124.6))) + s * float3(17.3, 31.7, 47.9);
    return frac(sin(k) * 43758.5453) * 2 - 1;
}

float TRLocalVisibility(float3 lightPosition, float3 positionWS, int lightIndex)
{
    // A surface facing away gets nothing from the light: no ray needed. The haze has no normal.
    if (dot(_TRNormal, lightPosition - positionWS) < 0) return 0;
    float3 origin = positionWS + _TRNormal * 0.003;
    float hardware = TRMetalVisibility(positionWS, (uint)lightIndex + 1u);
    if (hardware >= 0) return hardware;
    float radius = TRLightRadius(lightPosition);
    int samples = max(1, (int)_TRRaySamples);
    float lit = 0;
    [loop] for (int s = 0; s < samples; ++s)
    {
        float3 target = lightPosition;
        if (samples > 1) target += TRJitter(positionWS, s) * radius * 0.5;
        float3 to = target - origin;
        float range = length(to);
        if (range - radius > 0.002) lit += TRTrace(origin, to / range, range - radius);
        else lit += 1;
    }
    return lit / samples;
}

float TRSunVisibility(float3 positionWS)
{
    if (dot(_TRNormal, _MainLightPosition.xyz) < 0) return 0;
    float hardware = TRMetalVisibility(positionWS, 0u);
    if (hardware >= 0) return hardware;
    float3 origin = positionWS + _TRNormal * 0.003;
    int samples = max(1, (int)_TRRaySamples);
    float lit = 0;
    [loop] for (int s = 0; s < samples; ++s)
    {
        float3 direction = _MainLightPosition.xyz;
        if (samples > 1) direction = normalize(direction + TRJitter(positionWS, s) * 0.005);
        lit += TRTrace(origin, direction, 1000);
    }
    return lit / samples;
}
#endif
