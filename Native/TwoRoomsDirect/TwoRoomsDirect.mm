#import <Metal/Metal.h>
#include "IUnityGraphics.h"
#include "IUnityGraphicsMetal.h"
#include <atomic>
#include <memory>
#include <vector>
#include <simd/simd.h>

// This plug-in uses the Unity queue after the surface prepass. No separate queue,
// CPU depth readback or frame-delayed visibility data.
static IUnityGraphicsMetalV2 *unity;
extern "C" void UnityPluginLoad(IUnityInterfaces *interfaces) {
    unity = interfaces->Get<IUnityGraphicsMetalV2>();
}
extern "C" void UnityPluginUnload() { unity = nullptr; }

static NSString *const source = @R"msl(
#include <metal_stdlib>
#include <metal_raytracing>
using namespace metal;
using namespace metal::raytracing;

struct Lamp { float4 positionRadius, axisCos, rangeSquared; };
// soft: lamp radius in metres, tangent of the sun's angular radius, frame number.
struct Frame { float4 eyeCount, sun; Lamp lamps[64]; float4 soft; };

// A point on a disc across the axis. The pattern changes every frame and TAA
// averages it, so one ray per light is enough for a soft edge.
inline float3 onDisc(float3 axis, uint2 xy, float frame, uint light, float radius) {
    // Two independent screen patterns (interleaved gradient noise), each stepped through
    // the R2 sequence in time, so that a few TAA frames cover the whole disc.
    float2 pixel = float2(xy);
    float u = fract(52.9829189f * fract(dot(pixel, float2(0.06711056f, 0.00583715f))));
    float v = fract(52.9829189f * fract(dot(pixel + float2(47, 17), float2(0.00583715f, 0.06711056f))));
    float step = frame + 7.f * float(light);
    u = fract(u + 0.7548776662f * step);
    v = fract(v + 0.5698402909f * step);
    float3 t = normalize(cross(axis, abs(axis.y) < 0.9f ? float3(0, 1, 0) : float3(1, 0, 0)));
    float3 b = cross(axis, t);
    return (t * cos(6.2831853f * v) + b * sin(6.2831853f * v)) * (radius * sqrt(u));
}

inline bool visible(instance_acceleration_structure scene, float3 p, float3 dir, float distance) {
    intersector<triangle_data, instancing> query;
    query.assume_geometry_type(geometry_type::triangle);
    query.accept_any_intersection(true);
    ray r(p, dir, 0.001f, distance);
    return query.intersect(r, scene, 0xff).type == intersection_type::none;
}

inline void testLamp(instance_acceleration_structure scene, constant Frame &f,
                     uint i, float3 p, uint2 xy, float radius, thread uint3 &bits) {
    constant Lamp &l = f.lamps[i];
    float3 delta = l.positionRadius.xyz - p;
    float d2 = dot(delta, delta);
    if (d2 > l.rangeSquared.x) return;
    float d = sqrt(d2);
    if (dot(-delta, l.axisCos.xyz) < l.axisCos.w * d) return;
    // Soft shadows aim anywhere on the lamp, never wider than what it ignores around itself.
    radius = min(radius, l.positionRadius.w);
    if (radius > 0 && d > l.positionRadius.w) {
        delta += onDisc(delta / d, xy, f.soft.z, i + 1, radius);
        d = length(delta);
    }
    float limit = d - l.positionRadius.w;
    if (limit <= 0.002f || visible(scene, p, delta / d, limit)) {
        uint bit = i + 1;
        bits[bit / 22] |= 1u << (bit % 22);
    }
}

// Each channel holds 22 exact integer bits in FP32: sun and up to 64 lamps.
// Positive w marks a completed surface sample. Preparation writes w <= 0.
kernel void directShadows(instance_acceleration_structure scene [[buffer(0)]],
                          constant Frame &f [[buffer(1)]],
                          texture2d<float, access::read_write> mask [[texture(0)]],
                          uint2 xy [[thread_position_in_grid]]) {
    float4 surface = mask.read(xy);
    if (surface.w >= 0) return;
    uint code = uint(-surface.w);
    float3 n = normalize(float3(code & 255, (code >> 8) & 255, code >> 16) / 127.5f - 1.f);
    float3 p = surface.xyz + n * 0.003f;
    uint3 bits = 0;
    if (f.sun.w > 0 && dot(n, f.sun.xyz) >= 0) {
        float3 toSun = f.sun.xyz;
        if (f.soft.y > 0) toSun = normalize(toSun + onDisc(toSun, xy, f.soft.z, 0, f.soft.y));
        if (visible(scene, p, toSun, 1000.f)) bits.x = 1;
    }
    for (uint i = 0; i < uint(f.eyeCount.w); ++i) {
        float3 delta = f.lamps[i].positionRadius.xyz - p;
        if (dot(n, delta) >= 0) testLamp(scene, f, i, p, xy, f.soft.x, bits);
    }
    mask.write(float4(float3(bits), distance(surface.xyz, f.eyeCount.xyz)), xy);
}

// The scattering pass samples along the camera ray, away from the surface.
// Reuse the same instances, including the current position of each door.
kernel void hazeShadows(instance_acceleration_structure scene [[buffer(0)]],
                        constant Frame &f [[buffer(1)]],
                        constant uint &steps [[buffer(2)]],
                        texture2d<float, access::read_write> mask [[texture(0)]],
                        uint2 xy [[thread_position_in_grid]]) {
    float4 sample = mask.read(xy);
    float end = length(sample.xyz);
    if (sample.w >= 0 || end <= 0 || end >= 64.f) return;
    float3 view = sample.xyz / end;
    float3 eye = f.eyeCount.xyz;
    uint lit = 0;
    if (f.sun.w > 0) {
        float dt = end / steps;
        float jitter = -sample.w - 1.f;
        for (uint j = 0; j < steps; ++j) {
            float3 p = eye + view * ((float(j) + jitter) * dt);
            if (visible(scene, p, f.sun.xyz, 1000.f)) ++lit;
        }
    }
    uint3 bits = 0;
    for (uint i = 0; i < uint(f.eyeCount.w); ++i) {
        float3 v = f.lamps[i].positionRadius.xyz - eye;
        float t = dot(v, view);
        float3 offset = v - t * view;
        float h = sqrt(dot(offset, offset) + .025f);
        float3 p = eye + view * clamp(t - h * .33f, 0.f, end);
        testLamp(scene, f, i, p, xy, 0.f, bits);    // the fog keeps one steady ray
    }
    // Preserve the segment length to reject mismatches with the final depth.
    mask.write(float4(float3(bits), float(lit + 1) * 64.f + end), xy);
}
)msl";

using V = simd_float4;
struct Lighting { V eyeCount, sun, lamps[64 * 3], soft; };
struct Instance { simd_float4x4 matrix; V enabled; };
struct State {
    id<MTLDevice> device;
    id<MTLComputePipelineState> pipeline, hazePipeline;
    id<MTLBuffer> vertices;
    std::vector<int> counts;
    NSMutableArray<id<MTLAccelerationStructure>> *bottom;
    id<MTLAccelerationStructure> top;

    std::vector<MTLAccelerationStructureInstanceDescriptor> last;
    std::atomic<int> completed{0}, hazeCompleted{0};
    std::atomic<bool> failed{false};

    id<MTLAccelerationStructure> build(id<MTLCommandBuffer> cmd, MTLAccelerationStructureDescriptor *desc) {
        auto sizes = [device accelerationStructureSizesWithDescriptor:desc];
        auto dest = [device newAccelerationStructureWithSize:sizes.accelerationStructureSize];
        auto scratch = [device newBufferWithLength:std::max<NSUInteger>(256, sizes.buildScratchBufferSize)
                                              options:MTLResourceStorageModePrivate];
        if (!dest || !scratch) return nil;
        auto encoder = [cmd accelerationStructureCommandEncoder];
        if (!encoder) return nil;
        [encoder buildAccelerationStructure:dest descriptor:desc scratchBuffer:scratch scratchBufferOffset:0];
        [encoder endEncoding];
        return dest;
    }

    bool prepare(id<MTLCommandBuffer> cmd, const Instance *instances) {
        if (!bottom) {
            bottom = [NSMutableArray new];
            NSUInteger offset = 0;
            for (int n : counts) {
                auto g = [MTLAccelerationStructureTriangleGeometryDescriptor descriptor];
                g.vertexBuffer = vertices;
                g.vertexBufferOffset = offset;
                g.vertexFormat = MTLAttributeFormatFloat3;
                g.vertexStride = sizeof(V);
                g.triangleCount = n;
                g.opaque = YES;
                auto desc = [MTLPrimitiveAccelerationStructureDescriptor descriptor];
                desc.geometryDescriptors = @[g];
                auto blas = build(cmd, desc);
                if (!blas) return false;
                [bottom addObject:blas];
                offset += n * 3 * sizeof(V);
            }
        }
        // Only the small instance tree changes while the doors slide.
        std::vector<MTLAccelerationStructureInstanceDescriptor> next(counts.size());
        for (size_t i = 0; i < counts.size(); ++i) {
            auto &dst = next[i];
            dst.accelerationStructureIndex = uint32_t(i);
            dst.mask = instances[i].enabled.x > 0 ? 0xff : 0;
            dst.options = MTLAccelerationStructureInstanceOptionOpaque;
            for (int c = 0; c < 4; ++c) {
                V v = instances[i].matrix.columns[c];
                dst.transformationMatrix.columns[c] = MTLPackedFloat3Make(v.x, v.y, v.z);
            }
        }
        size_t bytes = next.size() * sizeof(next[0]);
        if (top && !memcmp(last.data(), next.data(), bytes)) return true;
        auto desc = [MTLInstanceAccelerationStructureDescriptor descriptor];
        desc.instancedAccelerationStructures = bottom;
        desc.instanceCount = next.size();
        desc.instanceDescriptorBuffer = [device newBufferWithBytes:next.data() length:bytes options:MTLResourceStorageModeShared];
        if (!desc.instanceDescriptorBuffer) return false;
        top = build(cmd, desc);
        last.swap(next);
        return top != nil;
    }

    bool encode(id<MTLCommandBuffer> cmd, id<MTLTexture> output, const Lighting &lights, const Instance *instances,
                id<MTLTexture> haze = nil, uint32_t steps = 0) {
        if (haze && (!hazePipeline || !steps || steps > 64 ||
            haze.pixelFormat != MTLPixelFormatRGBA32Float || haze.device != device)) return false;
        if (!cmd || !output || output.pixelFormat != MTLPixelFormatRGBA32Float ||
            output.device != device || !prepare(cmd, instances)) return false;
        auto encoder = [cmd computeCommandEncoder];
        if (!encoder) return false;
        encoder.label = @"TwoRooms Metal direct shadows";
        [encoder setComputePipelineState:pipeline];
        for (id<MTLAccelerationStructure> item in bottom) [encoder useResource:item usage:MTLResourceUsageRead];
        [encoder setAccelerationStructure:top atBufferIndex:0];
        [encoder setBytes:&lights length:sizeof(lights) atIndex:1];
        [encoder setTexture:output atIndex:0];
        [encoder dispatchThreads:MTLSizeMake(output.width, output.height, 1)
           threadsPerThreadgroup:MTLSizeMake(8, 8, 1)];
        if (haze) {
            [encoder setComputePipelineState:hazePipeline];
            [encoder setBytes:&steps length:sizeof(steps) atIndex:2];
            [encoder setTexture:haze atIndex:0];
            [encoder dispatchThreads:MTLSizeMake(haze.width, haze.height, 1)
               threadsPerThreadgroup:MTLSizeMake(8, 8, 1)];
        }
        [encoder endEncoding];
        return true;
    }
};

using DirectHandle = std::shared_ptr<State>;
struct Job {
    DirectHandle state;
    id<MTLTexture> texture, haze;
    uint32_t steps;
    Lighting lighting;
    Instance instances[9];
};

// Keep each queued frame alive until the render thread consumes it, even
// when Unity stops Play or replaces the output texture after a resize.
static void UNITY_INTERFACE_API render(int, void *data) {
    @autoreleasepool {
        std::unique_ptr<Job> job(static_cast<Job *>(data));
        DirectHandle s = job->state;
        if (!unity || s->failed) return;
        // A Unity compute encoder may still be open here. Let Unity close and
        // submit its own buffer, then enqueue our work on the same ordered queue.
        unity->CommitCurrentCommandBuffer();
        auto cmd = [unity->CommandQueue() commandBuffer];
        if (!cmd || !s->encode(cmd, job->texture, job->lighting, job->instances, job->haze, job->steps)) {
            s->failed = true;
            return;
        }
        bool hasHaze = job->haze != nil;
        [cmd addCompletedHandler:^(id<MTLCommandBuffer> buffer) {
            if (buffer.status == MTLCommandBufferStatusCompleted) {
                ++s->completed;
                if (hasHaze) ++s->hazeCompleted;
            }
            else { s->failed = true; NSLog(@"TwoRooms direct shadows: %@", buffer.error); }
        }];
        [cmd commit];
    }
}

extern "C" DirectHandle *TRDirectCreate(const V *vertices, int total, const int *counts, int parts) {
    @autoreleasepool {
        if (!unity || !vertices || !counts || parts < 1 || parts > 9) return nullptr;
        auto s = std::make_shared<State>();
        s->device = unity->MetalDevice();
        if (![s->device supportsFamily:MTLGPUFamilyApple9] || !s->device.supportsRaytracing) return nullptr;
        int n = 0;
        for (int i = 0; i < parts; ++i) {
            if (counts[i] <= 0) return nullptr;
            n += counts[i];
        }
        if (n * 3 != total) return nullptr;
        s->counts.assign(counts, counts + parts);
        s->vertices = [s->device newBufferWithBytes:vertices length:total*sizeof(V) options:MTLResourceStorageModeShared];
        NSError *error = nil;
        auto library = [s->device newLibraryWithSource:source options:nil error:&error];
        auto function = [library newFunctionWithName:@"directShadows"];
        if (function) s->pipeline = [s->device newComputePipelineStateWithFunction:function error:&error];
        if (!s->pipeline || !s->vertices) {
            NSLog(@"TwoRooms direct shadows initialization: %@", error);
            return nullptr;
        }
        auto haze = [library newFunctionWithName:@"hazeShadows"];
        if (haze) s->hazePipeline = [s->device newComputePipelineStateWithFunction:haze error:&error];
        if (!s->hazePipeline) NSLog(@"TwoRooms haze shadows initialization: %@", error);
        return new DirectHandle(s);
    }
}

extern "C" UnityRenderingEventAndData TRDirectEvent() { return render; }
// Tells the scripts this build from one still loaded from before soft shadows.
extern "C" int TRDirectSoftShadows() { return 1; }
extern "C" int TRDirectStatus(DirectHandle *h) { return (*h)->failed ? -1 : (*h)->completed.load(); }
extern "C" void TRDirectDestroy(DirectHandle *h) { delete h; }
extern "C" int TRHazeStatus(DirectHandle *h) {
    return (*h)->hazePipeline ? (*h)->hazeCompleted.load() : -1;
}
extern "C" Job *TRDirectFrameV2(DirectHandle *h, void *texture, const Lighting *lighting,
                                 const Instance *instances, void *haze, uint32_t steps) {
    if (!texture || (*h)->failed) return nullptr;
    Job *job = new Job{};
    job->state = *h;
    job->texture = (__bridge id<MTLTexture>)texture;
    job->haze = (__bridge id<MTLTexture>)haze;
    job->steps = steps;
    job->lighting = *lighting;
    memcpy(job->instances, instances, (*h)->counts.size() * sizeof(Instance));
    return job;
}
