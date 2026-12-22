#include "platform_state.hpp"

#import <AppKit/AppKit.h>

namespace khaoz::platform {

void* cocoa_content_view(void* window) { return (__bridge void*)((__bridge NSWindow*)window).contentView; }

} // namespace khaoz::platform
