#ifndef TWO_ROOMS_RAYS_INCLUDED
#define TWO_ROOMS_RAYS_INCLUDED

// Planes of the visible surfaces. x: distance along the view axis as a float,
// y: octahedral normal of the geometry without relief.
float3 _RayEye, _RayCorner, _RayAcross, _RayUpward;
uint _RayFrame;
// Reflection gain, diffuse gain, source size and perceptual roughness scale.
float4 _TwoRoomsRaySettings;
float RayRoughness(float smoothness) { return saturate((1-smoothness)*_TwoRoomsRaySettings.w); }

// Use the original finish for the footprint of a stone wall, even when the
// preset polishes it. Keep the floor, glossy fittings and direct relief intact.
float WallFootprint(float3 plane, float smoothness)
{
    return (1-smoothstep(.04,.2,abs(plane.y))) * smoothstep(.35,.55,1-smoothness);
}

float3 ReflectionNormal(float3 plane, float3 relief, float wall)
{
    return normalize(lerp(relief,plane,.35*wall));
}
// Beyond this distance there is only the sky behind the window.
static const float Outside = 40;

float3 PixelRay(int2 px) { return _RayCorner + px.x*_RayAcross + px.y*_RayUpward; }

uint PackDirection(float3 n)
{
    n /= abs(n.x)+abs(n.y)+abs(n.z);
    float2 e = n.z < 0 ? (1-abs(n.yx)) * (n.xy < 0 ? -1 : 1) : n.xy;
    uint2 q = (uint2)round((e*.5+.5)*65534);
    return q.x | q.y << 16;
}

float3 UnpackDirection(uint v)
{
    float2 e = float2(v & 0xffff, v >> 16) / 32767 - 1;
    float3 n = float3(e, 1-abs(e.x)-abs(e.y));
    if (n.z < 0) n.xy = (1-abs(n.yx)) * (n.xy < 0 ? -1 : 1);
    return normalize(n);
}

// Two-dimensional golden ratio sequence along a Hilbert curve: neighbours in the
// picture and in time complement each other. A dimension is a constant shift.
float2 Sequence(uint2 px, uint turn, uint dimension)
{
    uint2 p = px & 63;
    uint index = 0;
    [unroll] for (uint s = 32; s > 0; s >>= 1)
    {
        uint2 r = (p & s) != 0;
        index += s*s*((3*r.x) ^ r.y);
        if (r.y == 0)
        {
            if (r.x) p = 63-p;
            p = p.yx;
        }
    }
    index += 288*turn;
    uint2 k = index*uint2(3242174889u,2447445413u) + dimension*uint2(2654435769u,1181783497u);
    return k * 2.3283062e-10;
}

void Frame(float3 n, out float3 u, out float3 v)
{
    float s = n.z < 0 ? -1 : 1, a = -1/(s+n.z), b = n.x*n.y*a;
    u = float3(1 + s*n.x*n.x*a, s*b, -s*n.x);
    v = float3(b, s + n.y*n.y*a, -n.y);
}

// Normal of a microfacet visible from v, GGX. Heitz 2018, "Sampling the GGX
// distribution of visible normals".
float3 Facet(float3 v, float3 n, float a, float2 xi)
{
    float3 x, y;
    Frame(n,x,y);
    float3 h = normalize(float3(a*dot(v,x),a*dot(v,y),max(1e-3,dot(v,n))));
    float len = h.x*h.x+h.y*h.y;
    float3 t1 = len > 1e-9 ? float3(-h.y,h.x,0)*rsqrt(len) : float3(1,0,0), t2 = cross(h,t1);
    float r = sqrt(xi.y), s, c;
    sincos(6.2831853*xi.x, s, c);
    float p1 = r*c, p2 = r*s, m = .5*(1+h.z);
    p2 = (1-m)*sqrt(1-p1*p1) + m*p2;
    float3 g = p1*t1 + p2*t2 + sqrt(max(0,1-p1*p1-p2*p2))*h;
    g = normalize(float3(a*g.x,a*g.y,max(1e-6,g.z)));
    return g.x*x + g.y*y + g.z*n;
}

float Smith(float n, float a2) { return sqrt(a2 + (1-a2)*n*n); }

// Rays per steradian around the reflection at a microfacet found by Facet.
float Density(float3 n, float3 v, float3 h, float a)
{
    float nv = max(1e-3,dot(n,v)), nh = saturate(dot(n,h)), a2 = a*a;
    return a2/(UNITY_PI*Square(nh*nh*(a2-1)+1)) * .5/(nv+Smith(nv,a2));
}

// Part of a narrow cone around d that leaves through the window: past the lip of
// the sill and both faces of the wall, between the bars and, from the entry, past
// the door frame and the leaf. Smaller things only show up in the traced rays.
// spread: half the width of the cone per metre. ahead: distance to the bars.
float WindowAhead(float3 p, float3 d, float spread, out float ahead)
{
    float x = min(-1e-4,d.x), depth = p.x-_Beam.x, lip = _Beam.x + (_Opening.x-_Window.x)/_Beam.y;
    ahead = -depth/x;
    float4 window = VisibleWindow(p);
    window.x = max(window.x, p.x > lip+.01 ? p.y + (_Opening.x-p.y)*depth/(p.x-lip) : _Opening.x);
    float2 at = p.yz + d.yz*ahead;
    float r = max(1e-3,spread*ahead/max(.2,-x)), wide = saturate(2*r/_Bars.y);
    float2 part = saturate((min(at+r,window.yw)-max(at-r,window.xz)) / (2*r));
    float bar = abs(frac((at.y-_Bars.x)/_Bars.y+.5)-.5)*_Bars.y, thick = _Bars.z*length(d.xz)/-x;
    float open = d.x < 0 ? part.x*part.y*lerp(bar > thick, saturate(1-2*thick/_Bars.y), wide) : 0;
    float2 target = clamp(at,_Opening.xz,_Opening.yw);
    return open * Portal(p,float3(_Beam.x,target),.001);
}

// The dust above the polished floor, only there it changes a reflection.
bool Shafts(float3 p, float3 d) { return p.y < .034 && d.y > 0; }

#if defined(SHADER_STAGE_COMPUTE)

// Triangles of TwoRoomsRayScene: the rooms, the lantern, the leaf.
struct RayTriangle { float4 p, e1, e2; };
StructuredBuffer<RayTriangle> _RayTriangles;
StructuredBuffer<uint4> _RayLooks;

struct Hit
{
    float t;
    float2 uv;
    uint id;
    // World to the coordinates of the triangle, for its normal. The movers keep
    // theirs in the coordinates of their meshes.
    float3x3 toMesh;
};
static const uint Miss = 0xffffffff;
static const float3x3 Unmoved = float3x3(1,0,0, 0,1,0, 0,0,1);

#if defined(TWO_ROOMS_RTX)

// Ray tracing units of the GPU.
#include "UnityRayQuery.cginc"
RaytracingAccelerationStructure _RayAccel;

Hit Trace(float3 o, float3 d, float reach, bool any, bool lantern)
{
    RayDesc ray;
    ray.Origin = o;
    ray.Direction = d;
    ray.TMin = 0;
    ray.TMax = reach;
    UnityRayQuery<RAY_FLAG_FORCE_OPAQUE> query;
    query.TraceRayInline(_RayAccel, any ? RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH : RAY_FLAG_NONE, lantern ? 3 : 1, ray);
    query.Proceed();
    Hit hit;
    bool found = query.CommittedStatus() == COMMITTED_TRIANGLE_HIT;
    hit.t = found ? query.CommittedRayT() : reach;
    hit.uv = found ? query.CommittedTriangleBarycentrics() : 0;
    // The instance number is the first triangle of the group.
    hit.id = found ? query.CommittedInstanceID() + query.CommittedPrimitiveIndex() : Miss;
    hit.toMesh = Unmoved;
    if (found) hit.toMesh = (float3x3)query.CommittedWorldToObject3x4();
    return hit;
}

#else

// The same rays on any GPU with compute shaders. A node holds the bounds of its
// two children; w: child node or first triangle, number of triangles.
struct RayNode { float4 lowA, highA, lowB, highB; };
StructuredBuffer<RayNode> _RayNodes;
uint2 _RayRoots;
static uint Stack[32];

bool Slab(float3 low, float3 high, float3 o, float3 inv, float reach, out float near)
{
    float3 a = (low-o)*inv, b = (high-o)*inv, lo = min(a,b), hi = max(a,b);
    near = max(max(lo.x,lo.y),max(lo.z,0));
    return near <= min(min(hi.x,hi.y),min(hi.z,reach));
}

void Triangles(uint first, uint count, float3 o, float3 d, inout Hit hit)
{
    for (uint i = first; i < first+count; ++i)
    {
        RayTriangle k = _RayTriangles[i];
        float3 s1 = cross(d,k.e2.xyz), s = o-k.p.xyz, s2 = cross(s,k.e1.xyz);
        float inv = 1/dot(s1,k.e1.xyz), u = dot(s,s1)*inv, v = dot(d,s2)*inv, t = dot(k.e2.xyz,s2)*inv;
        if (u >= 0 && v >= 0 && u+v <= 1 && t > 0 && t < hit.t)
        {
            hit.t = t;
            hit.uv = float2(u,v);
            hit.id = i;
        }
    }
}

void Traverse(uint node, float3 o, float3 d, bool any, inout Hit hit)
{
    float3 inv = 1/(abs(d) < 1e-7 ? 1e-7 : d);
    uint top = 0;
    [loop] while (true)
    {
        RayNode n = _RayNodes[node];
        float ta, tb;
        bool a = Slab(n.lowA.xyz,n.highA.xyz,o,inv,hit.t,ta), b = Slab(n.lowB.xyz,n.highB.xyz,o,inv,hit.t,tb);
        uint ca = asuint(n.highA.w), cb = asuint(n.highB.w);
        if (a && ca)
        {
            Triangles(asuint(n.lowA.w),ca,o,d,hit);
            a = false;
        }
        if (b && cb)
        {
            Triangles(asuint(n.lowB.w),cb,o,d,hit);
            b = false;
        }
        if (any && hit.id != Miss) return;
        uint na = asuint(n.lowA.w), nb = asuint(n.lowB.w);
        if (a && b)
        {
            Stack[top++] = ta < tb ? nb : na;
            node = ta < tb ? na : nb;
        }
        else if (a) node = na;
        else if (b) node = nb;
        else if (top) node = Stack[--top];
        else return;
    }
}

// Rows from the world to the mesh, bounds in the world, first node.
struct RayMover { float4 x, y, z; float3 low; uint root; float3 high; uint unused; };
StructuredBuffer<RayMover> _RayMovers;
uint _RayMoverCount;

void Movers(float3 o, float3 d, bool any, inout Hit hit)
{
    float3 inv = 1/(abs(d) < 1e-7 ? 1e-7 : d);
    [loop] for (uint i = 0; i < _RayMoverCount && !(any && hit.id != Miss); ++i)
    {
        RayMover m = _RayMovers[i];
        float near, reach = hit.t;
        if (!Slab(m.low,m.high,o,inv,reach,near)) continue;
        // The direction stays as long as it comes out, so t stays in world metres.
        float3x3 toMesh = float3x3(m.x.xyz,m.y.xyz,m.z.xyz);
        Traverse(m.root, mul(toMesh,o)+float3(m.x.w,m.y.w,m.z.w), mul(toMesh,d), any, hit);
        if (hit.t < reach) hit.toMesh = toMesh;
    }
}

Hit Trace(float3 o, float3 d, float reach, bool any, bool lantern)
{
    Hit hit;
    hit.t = reach;
    hit.uv = 0;
    hit.id = Miss;
    hit.toMesh = Unmoved;
    Traverse(0,o,d,any,hit);
    // Both instances share one leaf hierarchy in closed entry coordinates.
    if (!any || hit.id == Miss) Traverse(_RayRoots.y,o-float3(_TwoRoomsDoors.x,0,0),d,any,hit);
    if (!any || hit.id == Miss) Traverse(_RayRoots.y,o-float3(_TwoRoomsDoors.y,0,WindowDoorZ),d,any,hit);
    if (lantern) Traverse(_RayRoots.x,o,d,any,hit);
    // Last: only their hits need the matrix.
    Movers(o,d,any,hit);
    return hit;
}

#endif

// The lamp's distribution already contains its hood and reflector, so rays
// towards the lights ignore the lantern.
bool Blocked(float3 o, float3 d, float reach) { return Trace(o,d,reach,true,false).id != Miss; }

#endif
#endif
