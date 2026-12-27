#ifndef TWO_ROOMS_LIGHT_INCLUDED
#define TWO_ROOMS_LIGHT_INCLUDED

// Shared by the direct light, the air and (mirrored in TwoRoomsRadiosity.cs)
// the light transfer. Units: intensity is E/pi, for the lamp at one metre, so
// diffuse radiance is linear albedo * intensity * NoL.

// Actual leaf displacements in metres, shared by deferred, air, GI and rays.
float2 _TwoRoomsDoors;
static const float WindowDoorZ = 8.18;
static const float ForkX = 6;
static const float WallHalf = .49;
static const float DoorHalf = 1.73;

int Interior(float3 p)
{
    // At the ends of the crossbar z overlaps both rooms, behind solid walls.
    if (p.x >= ForkX-.001) return 3;
    return p.z < 0 ? 0 : (p.z > WindowDoorZ ? 1 : 2);
}

void InteriorBounds(int room, out float3 low, out float3 high)
{
    if (room == 3)
    {
        low = float3(ForkX,0,-11.51);
        high = float3(13.2,4.2,19.69);
    }
    else if (room == 2)
    {
        low = float3(-15.6,0,WallHalf);
        high = float3(ForkX,4.2,WindowDoorZ-WallHalf);
    }
    else
    {
        low = float3(-4.153846,0,room == 0 ? -7.7 : WindowDoorZ+WallHalf);
        high = float3(4.153846,4.2,room == 0 ? -WallHalf : WindowDoorZ+7.7);
    }
}

// Connected volumes depend on the *clear* opening, not on whether the
// animation has started. The leaf overlaps its jamb when fully closed.
bool2 OpenDoors() { return _TwoRoomsDoors > (1.8-DoorHalf); }

bool Separated(int from, int to)
{
    bool2 open = OpenDoors();
    return from != to && ((!open.x && (from == 0 || to == 0)) ||
                         (!open.y && (from == 1 || to == 1)));
}

// Distance inside the unobstructed part of the opening. The wall is thick:
// both reveals and the leading edge of the moving leaf must clear the segment.
float DoorGap(float3 a, float3 b, float z, float shift)
{
    if (shift <= 0 || abs(b.z-a.z) < 1e-6) return -1;
    float2 slope = (b.xy-a.xy)/(b.z-a.z);
    float2 at = a.xy + slope*(z-a.z);
    float2 first = at + slope*max(-WallHalf,min(a.z,b.z)-z);
    float2 last = at + slope*min(WallHalf,max(a.z,b.z)-z);
    float frame = min(DoorHalf-max(abs(first.x),abs(last.x)),3.73-max(first.y,last.y));
    return min(frame,shift-1.8-at.x);
}

// A straight light path must clear each intervening partition. Soften only
// the inside of a gap, never extend the aperture into solid masonry.
float Portal(float3 a, float3 b, float softness)
{
    int from = Interior(a), to = Interior(b);
    if (from == to) return 1;
    float gap = 1;
    if (from == 0 || to == 0) gap = DoorGap(a,b,0,_TwoRoomsDoors.x);
    if (from == 1 || to == 1) gap = min(gap,DoorGap(a,b,WindowDoorZ,_TwoRoomsDoors.y));
    if (from == 3 || to == 3)
    {
        float z = a.z + (b.z-a.z)*saturate((ForkX-a.x)/(b.x-a.x));
        gap = min(gap,min(z-WallHalf,WindowDoorZ-WallHalf-z));
    }
    return smoothstep(0,softness,gap);
}

// Support of the directional source. Outside this projection a shadow map
// miss (or the end of a shadow cascade) cannot admit exterior light.
bool SunPath(float3 p, float4 beam, float4 opening)
{
    float2 at = p.yz - (p.x-beam.x)*beam.yz;
    return p.x >= beam.x-.18 && all(at > opening.xz-.08) && all(at < opening.yw+.08)
        && Portal(p,float3(beam.x,at),.001) > 0;
}

// Projected area of the opal dome, occluded above the horizon by the
// flush mounting ring. Fitted to the light traced from the glass of
// Pendant.asset. Keep in sync with TwoRoomsRadiosity.Sample.
static const float2 DomeSize = float2(.145,.071);
float PendantProfile(float down)
{
    float d = saturate(down);
    return smoothstep(-.55,0,down) * (.46 + .56*d);
}

float DomeIrradiance(float down, float distance)
{
    // The ring shades the ceiling around the lamp. The near-field return of
    // the drum itself is in Pendant.shader.
    return smoothstep(.55,.70,distance) * PendantProfile(down);
}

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
