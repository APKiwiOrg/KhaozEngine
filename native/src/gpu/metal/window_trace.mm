#include "window_trace.hpp"

#include "gpu/abi.hpp"

#import <Metal/Metal.h>

namespace khaoz::metal {

window_trace::buffer_ticket window_trace::admit_buffer(khaoz_gpu_handle owner) {
    const std::lock_guard lock(admission_);
    if (starting_)
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY,
                    "The Metal queue is starting a frame trace", owner);
    return unsubmitted_;
}

void window_trace::start_if_ready(MTL::CommandQueue& queue, const khaoz_gpu_trace_arm_desc& arm) {
    if (arm.has_arm(arm.context) == 0)
        return;
    std::unique_lock lock(admission_);
    // MTLCaptureManager omits command buffers created before capture starts.
    if (unsubmitted_.use_count() != 1)
        return;
    starting_ = true;
    holds_submission_.store(false);
    lock.unlock();
    const struct start_reservation {
        std::unique_lock<std::mutex>& lock;
        bool& starting;
        ~start_reservation() {
            lock.lock();
            starting = false;
        }
    } reservation{lock, starting_};
    if (const char* path = arm.take_arm(arm.context))
        start(queue, path);
}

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
