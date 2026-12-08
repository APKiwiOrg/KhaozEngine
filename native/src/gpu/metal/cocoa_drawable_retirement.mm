#include "cocoa_frame_drawable.hpp"

#import <Metal/Metal.h>
#import <objc/runtime.h>

@interface KhaozDrawableRetirement : NSObject {
  @public
    std::shared_ptr<std::atomic_bool> retired;
}
@end

@implementation KhaozDrawableRetirement
- (void)dealloc {
    retired->store(true);
}
@end

namespace khaoz::metal {

void observe_cocoa_drawable_release(MTL::Drawable& drawable, std::shared_ptr<std::atomic_bool> retired) {
    // Core Animation can drop a drawable without delivering its presented handler.
    static char retirement_key;
    auto* lifetime = [KhaozDrawableRetirement new];
    if (lifetime == nil)
        throw std::bad_alloc{};
    lifetime->retired = std::move(retired);
    objc_setAssociatedObject((__bridge id<MTLDrawable>)&drawable, &retirement_key, lifetime,
                             OBJC_ASSOCIATION_RETAIN_NONATOMIC);
}

} // namespace khaoz::metal
