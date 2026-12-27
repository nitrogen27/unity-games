#ifndef TWO_ROOMS_LAMP_LIGHT_INCLUDED
#define TWO_ROOMS_LAMP_LIGHT_INCLUDED

// Direct light of a source with a visible size: the lantern and the sun in
// TwoRoomsDeferred.shader, the ceiling lamps in TwoRoomsLightScattering.shader.
#include "UnityStandardBRDF.cginc"
#include "TwoRoomsLight.cginc"

float _TwoRoomsFrame;

// Interleaved gradient noise, other values in every frame for the TAA.
float Grain(float2 pixel)
{
    return frac(52.9829189 * frac(dot(pixel + 5.588238*_TwoRoomsFrame, float2(.06711056,.00583715))));
}

// Light reflected to v per unit of irradiance at normal incidence.
// l: to the centre of the source, s: to its point in the highlight.
float3 Reflected(float3 albedo, float3 specular, float perceptual, float3 n, float3 v, float3 l, float3 s, float ns, float energy)
{
    float rough = max(.002, perceptual*perceptual);
    float3 h = normalize(l+v), hs = normalize(s+v);
    float nv = abs(dot(n,v)), nl = saturate(dot(n,l));
    float3 rgb = albedo * (DisneyDiffuse(nv,nl,saturate(dot(l,h)),perceptual) * nl);
    return rgb + FresnelTerm(specular,saturate(dot(s,hs))) * (energy * UNITY_PI * ns *
        SmithJointGGXVisibilityTerm(ns,nv,rough) * GGXTerm(saturate(dot(n,hs)),rough));
}

// Highlight of a sphere instead of a point. vec: from its centre.
float3 SphereHighlight(float3 vec, float dist, float3 n, float3 v, float perceptual, float radius, out float energy)
{
    float rough = max(.002, perceptual*perceptual);
    float3 mirror = reflect(-v,n);
    float3 offset = vec - dot(vec,mirror)*mirror;
    energy = rough / saturate(rough + radius/(2*dist));
    energy *= energy;
    return normalize(offset * saturate(radius / max(1e-4,length(offset))) - vec);
}

// The shader defines how it reads its shadow maps before this file. w lies on the
// cube of the map, distances are measured along the axis of its face.
//   Search, Samples          rays that look for casters, rays through the penumbra
//   MapSize()                texels along an edge
//   Caster(w, lamp)          distance to the first caster in the texel at w
//   Lit(w, distance, lamp)   1 where nothing is nearer than the distance
#if defined(LAMP_SHADOW)
// The comparison needs derivatives on the other APIs.
#if defined(SHADER_API_METAL) || defined(SHADER_API_D3D11)
    #define SKIP [branch]
#else
    #define SKIP
#endif

float3 OnCube(float3 w)
{
    float3 a = abs(w);
    return w / max(a.x, max(a.y,a.z));
}

// Penumbra of the glass itself. First find the mean distance of the casters,
// then average over the part of the glass they can cover.
float LampShadow(float3 vec, float dist, float3 n, float grain, float2 glass, float nearestCaster, uint lamp)
{
    float3 dir = vec / dist;
    float3 u = normalize(cross(dir,float3(0,1,0)) + float3(1e-4,0,0)), v = cross(u,dir);
    // The rooms are axis-aligned. A plane through the receiver keeps
    // surfaces at grazing incidence from shadowing themselves.
    float3 a = abs(n), axis = step(a.yzx,a) * step(a.zxy,a);
    float plane = dot(axis,vec);
    float2 turn;
    sincos(6.2831853*grain, turn.y, turn.x);

    float2 reach = glass * max(0, 1/nearestCaster - 1/dist);
    float grid = .5*MapSize(), sum = 0, hits = 0;
    [unroll] for (int k = 0; k < Search; ++k)
    {
        float2 d = float2(cos(2.399963*k),sin(2.399963*k));
        d = sqrt((k+.5)/Search) * reach * float2(d.x*turn.x-d.y*turn.y, d.x*turn.y+d.y*turn.x);
        float3 w = OnCube(dir + u*d.x + v*d.y);
        // The plane where the texel has measured it.
        float3 centre = abs(w) < .99999 ? (floor(w*grid)+.5)/grid : w;
        float own = plane / dot(axis,centre), far = 1.6*dist/length(w);
        own = own > 0 ? min(own,far) : far;
        float z = Caster(w,lamp), hit = step(z, own*.985 - .012);
        sum += z*length(w)*hit;
        hits += hit;
    }
    // Fully lit: most of the picture.
    float visibility = 1;
    SKIP if (hits >= 1)
    {
        float front = sum / hits;
        float2 spread = glass * max(0, 1/front - 1/dist);
        float lit = 0;
        [unroll] for (int j = 0; j < Samples; ++j)
        {
            // Denser in the middle: the opal glass is brightest there.
            float2 d = float2(cos(2.399963*j),sin(2.399963*j));
            d = 1.12 * pow((j+.5)/Samples,.72) * spread * float2(d.x*turn.x-d.y*turn.y, d.x*turn.y+d.y*turn.x);
            float3 w = OnCube(dir + u*d.x + v*d.y);
            float own = plane / dot(axis,w);
            own = own > 0 ? own*.985 - .012 : 1e3;
            lit += Lit(w, min(own, .5*(front+dist)/length(w)), lamp);
        }
        visibility = lit / Samples;
    }
    return visibility;
}
#endif
#endif
