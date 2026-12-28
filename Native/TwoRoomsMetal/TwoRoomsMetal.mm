#import <Metal/Metal.h>
#include <simd/simd.h>

// Only the first diffuse hit is traced here. No Unity textures or command
// buffers cross the ABI. The render loop polls one small batch, never waits.
static NSString *const source = @R"msl(
#include <metal_stdlib>
#include <metal_raytracing>
using namespace metal;
using namespace metal::raytracing;

struct Sample { float4 originRange, direction; };
struct Hit { float distance; int face; };

kernel void firstHit(primitive_acceleration_structure geometry [[buffer(0)]],
                     device const Sample *samples [[buffer(1)]],
                     device Hit *hits [[buffer(2)]],
                     uint i [[thread_position_in_grid]])
{
    Sample s = samples[i];
    ray r(s.originRange.xyz, s.direction.xyz, 0.005f, s.originRange.w);
    intersector<triangle_data> query;
    query.assume_geometry_type(geometry_type::triangle);
    auto h = query.intersect(r, geometry);
    hits[i] = h.type == intersection_type::triangle
        ? Hit{h.distance, int(h.primitive_id / 2)} : Hit{0.f, -1};
}
)msl";

struct Context {
    id<MTLDevice> device;
    id<MTLCommandQueue> queue;
    id<MTLComputePipelineState> pipeline;
    id<MTLBuffer> vertices, scratch, input, output;
    id<MTLAccelerationStructure> geometry;
    id<MTLCommandBuffer> pending;
    int count = 0;

    id<MTLBuffer> buffer(id<MTLBuffer> old, NSUInteger bytes) {
        return old.length >= bytes ? old :
            [device newBufferWithLength:bytes options:MTLResourceStorageModeShared];
    }

    bool build(id<MTLCommandBuffer> cmd, const simd_float4 *positions, int faces) {
        const NSUInteger bytes = sizeof(simd_float4) * 6 * faces;
        vertices = buffer(vertices, bytes);
        if (!vertices) return false;
        memcpy(vertices.contents, positions, bytes);
        auto triangles = [MTLAccelerationStructureTriangleGeometryDescriptor descriptor];
        triangles.vertexBuffer = vertices;
        triangles.vertexStride = sizeof(simd_float4);
        triangles.vertexFormat = MTLAttributeFormatFloat3;
        triangles.triangleCount = 2 * faces;
        triangles.opaque = YES;
        auto desc = [MTLPrimitiveAccelerationStructureDescriptor descriptor];
        desc.geometryDescriptors = @[triangles];
        auto sizes = [device accelerationStructureSizesWithDescriptor:desc];
        if (geometry.size < sizes.accelerationStructureSize)
            geometry = [device newAccelerationStructureWithSize:sizes.accelerationStructureSize];
        scratch = buffer(scratch, sizes.buildScratchBufferSize);
        if (!geometry || !scratch) return false;
        auto encoder = [cmd accelerationStructureCommandEncoder];
        if (!encoder) return false;
        [encoder buildAccelerationStructure:geometry descriptor:desc scratchBuffer:scratch scratchBufferOffset:0];
        [encoder endEncoding];
        return true;
    }
};

extern "C" Context *TRCreate() {
    @autoreleasepool {
        auto device = MTLCreateSystemDefaultDevice();
        // supportsRaytracing alone is also true on some software implementations.
        if (![device supportsFamily:MTLGPUFamilyApple9] || !device.supportsRaytracing) return nullptr;
        NSError *error = nil;
        auto library = [device newLibraryWithSource:source options:nil error:&error];
        auto function = [library newFunctionWithName:@"firstHit"];
        auto pipeline = function ? [device newComputePipelineStateWithFunction:function error:&error] : nil;
        auto queue = [device newCommandQueue];
        if (!pipeline || !queue) {
            NSLog(@"TwoRooms Metal initialization failed: %@", error);
            return nullptr;
        }
        auto c = new Context{};
        c->device = device;
        c->pipeline = pipeline;
        c->queue = queue;
        return c;
    }
}

extern "C" int TRSubmit(Context *c, const simd_float4 *vertices, int faces,
                        const simd_float4 *samples, int count) {
    @autoreleasepool {
        if (!c || c->pending || count <= 0 || !samples) return 0;
        auto cmd = [c->queue commandBuffer];
        cmd.label = @"TwoRooms Metal first bounce";
        if (faces > 0 && (!vertices || !c->build(cmd, vertices, faces))) return 0;
        if (!c->geometry) return 0;
        NSUInteger bytes = sizeof(simd_float4) * 2 * count;
        c->input = c->buffer(c->input, bytes);
        c->output = c->buffer(c->output, sizeof(simd_float2) * count);
        if (!c->input || !c->output) return 0;
        memcpy(c->input.contents, samples, bytes);
        auto encoder = [cmd computeCommandEncoder];
        if (!encoder) return 0;
        [encoder setComputePipelineState:c->pipeline];
        [encoder setAccelerationStructure:c->geometry atBufferIndex:0];
        [encoder setBuffer:c->input offset:0 atIndex:1];
        [encoder setBuffer:c->output offset:0 atIndex:2];
        [encoder dispatchThreads:MTLSizeMake(count,1,1)
           threadsPerThreadgroup:MTLSizeMake(c->pipeline.threadExecutionWidth,1,1)];
        [encoder endEncoding];
        c->pending = cmd;
        c->count = count;
        [cmd commit];
        return 1;
    }
}

extern "C" int TRPoll(Context *c, void *hits, int capacity) {
    @autoreleasepool {
        if (!c || !c->pending || !hits || capacity < c->count) return -1;
        auto state = c->pending.status;
        if (state == MTLCommandBufferStatusError) {
            NSLog(@"TwoRooms Metal dispatch failed: %@", c->pending.error);
            return -1;
        }
        if (state != MTLCommandBufferStatusCompleted) return 0;
        memcpy(hits, c->output.contents, sizeof(simd_float2) * c->count);
        c->pending = nil;
        return c->count;
    }
}

extern "C" void TRDestroy(Context *c) {
    // The default command buffer retains its resources until GPU completion.
    delete c;
}
