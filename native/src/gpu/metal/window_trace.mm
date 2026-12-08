#include "window_trace.hpp"

#import <Metal/Metal.h>

namespace khaoz::metal {

void window_trace::start(MTL::CommandQueue& queue, const char* path) noexcept {
    @autoreleasepool {
        @try {
            auto* manager = [MTLCaptureManager sharedCaptureManager];
            if (manager.isCapturing || ![manager supportsDestination:MTLCaptureDestinationGPUTraceDocument])
                return;
            auto* filename = [NSString stringWithUTF8String:path];
            if (filename.length == 0)
                return;
            auto* descriptor = [MTLCaptureDescriptor new];
            descriptor.captureObject = (__bridge id<MTLCommandQueue>)&queue;
            descriptor.destination = MTLCaptureDestinationGPUTraceDocument;
            descriptor.outputURL = [NSURL fileURLWithPath:filename];
            active_ = [manager startCaptureWithDescriptor:descriptor error:nullptr];
        } @catch (NSException*) {
            active_ = false;
        }
    }
}

void window_trace::stop() noexcept {
    if (!active_)
        return;
    @autoreleasepool {
        @try {
            [[MTLCaptureManager sharedCaptureManager] stopCapture];
        } @catch (NSException*) {
        }
        active_ = false;
    }
}

} // namespace khaoz::metal
