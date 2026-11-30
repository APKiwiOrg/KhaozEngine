#include "platform_state.hpp"

#import <Foundation/Foundation.h>

namespace khaoz::platform {

void configure_cocoa_input_preferences() {
    @autoreleasepool {
        NSUserDefaults* defaults = [NSUserDefaults standardUserDefaults];
        NSMutableDictionary* options = [[defaults volatileDomainForName:NSArgumentDomain] mutableCopy];
        if (options == nil)
            options = [NSMutableDictionary dictionary];

        // SDL registers defaults only while setting up NSApp. Use process-local overrides for existing hosts too.
        options[@"ApplePressAndHoldEnabled"] = @NO;
        options[@"AppleMomentumScrollSupported"] = @YES;
        [defaults setVolatileDomain:options forName:NSArgumentDomain];
    }
}

} // namespace khaoz::platform
