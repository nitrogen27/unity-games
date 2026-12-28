#ifndef TWO_ROOMS_FORWARD_INCLUDED
#define TWO_ROOMS_FORWARD_INCLUDED

#pragma target 4.5
#pragma vertex RoomVertex
#pragma fragment RoomFragment
#pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
#pragma multi_compile_fragment _ _ADDITIONAL_LIGHTS
#pragma multi_compile_fragment _ _CLUSTER_LIGHT_LOOP
#pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
#pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
#pragma multi_compile_fragment _ _SHADOWS_PCSS
#pragma multi_compile_fragment _ _SCREEN_SPACE_IRRADIANCE
#pragma multi_compile_fragment _ _SCREEN_SPACE_REFLECTION
#pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
#pragma multi_compile_fragment _ _LIGHT_COOKIES
#pragma multi_compile _ _LIGHT_FALLOFF_QUADRATIC

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

struct RoomAttributes
{
    float3 positionOS : POSITION;
    float3 normalOS : NORMAL;
    float2 uv : TEXCOORD0;
    half4 color : COLOR;
};

struct RoomVaryings
{
    float4 positionCS : SV_POSITION;
    float3 positionWS : TEXCOORD0;
    float3 normalWS : TEXCOORD1;
    float2 uv : TEXCOORD2;
    float3 positionOS : TEXCOORD3;
    float3 normalOS : TEXCOORD4;
    half kind : TEXCOORD5;
};

RoomVaryings RoomVertex(RoomAttributes vertex)
{
    RoomVaryings o;
    o.positionOS = vertex.positionOS;
    o.normalOS = vertex.normalOS;
    o.positionWS = TransformObjectToWorld(vertex.positionOS);
    o.positionCS = TransformWorldToHClip(o.positionWS);
    o.normalWS = TransformObjectToWorldNormal(vertex.normalOS);
    o.kind = vertex.color.r;
    o.uv = vertex.uv;
    return o;
}

void RoomMaterial(RoomVaryings i, float3 viewWS, inout SurfaceData surface, inout float3 normalWS);

float4 RoomFragment(RoomVaryings input) : SV_Target
{
    SurfaceData s = (SurfaceData)0;
    s.alpha = s.occlusion = 1;
    s.normalTS = half3(0, 0, 1);
    float3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
    float3 n = normalize(input.normalWS);
    RoomMaterial(input, view, s, n);

    InputData d = (InputData)0;
    d.positionCS = input.positionCS;
    d.positionWS = input.positionWS;
    d.normalWS = n;
    d.viewDirectionWS = view;
    d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
    d.shadowCoord = TransformWorldToShadowCoord(d.positionWS, false);
    d.preExposureMultiplier = GetPreExposureMultiplier();

    // URP supplies Surface Cache GI through the screen-space irradiance keyword.
    GIParams gi = (GIParams)0;
    gi.positionWS = d.positionWS;
    gi.normalWS = d.normalWS;
    gi.viewDirWS = d.viewDirectionWS;
    gi.positionSS = input.positionCS.xy;
    InitializeBakedGI(gi, d.bakedGI, d.shadowMask);
    float4 color = UniversalFragmentPBR(d, s, false, true, false, false, true, false, true);
    return float4(ClampExposed(d.preExposureMultiplier * color.rgb), 1);
}
#endif
