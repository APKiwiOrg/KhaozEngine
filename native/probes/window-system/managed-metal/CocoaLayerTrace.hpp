#pragma once

#import <QuartzCore/CAMetalLayer.h>

namespace layer_trace {
void watch(CAMetalLayer* layer);
void will_acquire(CAMetalLayer* layer);
void acquired(id<CAMetalDrawable> drawable);
void present(id<MTLDrawable> drawable);
} // namespace layer_trace
