// Standalone Metal regression, using exactly the kernel and BLAS/TLAS builder used by Unity.
#include "TwoRoomsDirect.mm"
#include <cassert>

int main() { @autoreleasepool {
    id<MTLDevice> device = MTLCreateSystemDefaultDevice();
    if (![device supportsFamily:MTLGPUFamilyApple9] || !device.supportsRaytracing) return 2;
    State s;
    s.device = device;
    NSError *error = nil;
    auto library = [device newLibraryWithSource:source options:nil error:&error];
    if (!library) { NSLog(@"%@",error); return 1; }
    auto function = [library newFunctionWithName:@"directShadows"];
    s.pipeline = [device newComputePipelineStateWithFunction:function error:&error];
    if (!s.pipeline) { NSLog(@"%@",error); return 1; }
    auto hazeFunction = [library newFunctionWithName:@"hazeShadows"];
    s.hazePipeline = [device newComputePipelineStateWithFunction:hazeFunction error:&error];
    if (!s.hazePipeline) { NSLog(@"%@",error); return 1; }
    NSLog(@"Metal RT device: %@", device.name);
    auto queue = [device newCommandQueue];
    V vertices[] = {{-1,-1,6,0},{1,-1,6,0},{0,1,6,0}, {-1,-1,1,0},{1,-1,1,0},{0,1,1,0}};
    s.counts = {1,1};
    s.vertices = [device newBufferWithBytes:vertices length:sizeof(vertices) options:MTLResourceStorageModeShared];
    auto descriptor = [MTLTextureDescriptor texture2DDescriptorWithPixelFormat:MTLPixelFormatRGBA32Float
                                                                        width:1 height:1 mipmapped:NO];
    descriptor.usage = MTLTextureUsageShaderRead | MTLTextureUsageShaderWrite;
    descriptor.storageMode = MTLStorageModeShared;
    auto map = [device newTextureWithDescriptor:descriptor];
    auto haze = [device newTextureWithDescriptor:descriptor];
    Lighting f{};
    f.eyeCount = {0,0,2,64};
    f.sun = {0,0,1,1};
    for (int i=0; i<64; i++) {
        f.lamps[3*i] = {0,0,3,.01f};
        f.lamps[3*i+1] = {0,0,0,-1};
        f.lamps[3*i+2] = {16,0,0,0};
    }
    f.lamps[3] = {0,0,.5f,.01f}; // light before the blocker
    f.lamps[7] = {0,0,1,.9f};    // spot facing away
    Instance instances[2] = {{matrix_identity_float4x4,{1}}, {matrix_identity_float4x4,{1}}};
    for (int i=0; i<5; ++i) {
        instances[1].matrix.columns[3].x = i == 1 ? 4 : 0;
        instances[1].enabled.x = i == 2 ? 0 : 1;
        instances[0].enabled.x = i == 2 || i == 3 ? 0 : 1;
        V pixel = {0,0,0,-float(0xff8080)};
        MTLRegion region = MTLRegionMake2D(0,0,1,1);
        [map replaceRegion:region mipmapLevel:0 withBytes:&pixel bytesPerRow:16];
        V segment = {0,0,i == 3 ? -2.f : -.5f,-1.5f};
        [haze replaceRegion:region mipmapLevel:0 withBytes:&segment bytesPerRow:16];
        auto cmd = [queue commandBuffer];
        assert(s.encode(cmd, map, f, instances, haze, 10));
        [cmd commit];
        [cmd waitUntilCompleted];
        if (cmd.error) { NSLog(@"%@", cmd.error); return 1; }
        [map getBytes:&pixel bytesPerRow:16 fromRegion:region mipmapLevel:0];
        printf("case %d: masks %x %x %x depth %.2f\n",i,int(pixel.x),int(pixel.y),int(pixel.z),pixel.w);
        bool open = i == 1 || i == 2;
        assert(int(pixel.x) == (open ? (i==2 ? 0x3ffff7 : 0x3ffff6) : 4));
        assert(int(pixel.y) == (open ? 0x3fffff : 0));
        assert(int(pixel.z) == (open ? 0x1fffff : 0));
        assert(pixel.w == 2);
        [haze getBytes:&segment bytesPerRow:16 fromRegion:region mipmapLevel:0];
        int lit = int(segment.w / 64) - 1;
        printf("haze %d: masks %x %x %x sun %d/10\n", i, int(segment.x), int(segment.y), int(segment.z), lit);
        assert(lit == (i == 2 ? 10 : i == 3 ? 5 : 0));
        assert(segment.w - 64 * (lit + 1) == (i == 3 ? 2 : .5f));
        assert(int(segment.x) == (open || i == 3 ? 0x3ffff6 : 0x3ffff2));
        assert(int(segment.y) == 0x3fffff && int(segment.z) == 0x1fffff);
    }
    puts("Metal direct + haze shadows PASS");
} }
