#include "gpu_metal_command_witness.hpp"

#import <Foundation/Foundation.h>
#import <Metal/MTLComputeCommandEncoder.h>
#import <Metal/MTLRenderCommandEncoder.h>
#import <objc/message.h>
#import <objc/runtime.h>

#include <doctest/doctest.h>

#include <atomic>
#include <string>

namespace khaoz::gpu::test {
namespace {

SEL driver_selector(SEL selector) {
    return sel_registerName((std::string("witnessed_") + sel_getName(selector)).c_str());
}

struct encoder_classes {
    Class driver;
    Class witness;
};

uint32_t intercept(encoder_classes encoder, Protocol* commands, BOOL required) {
    unsigned int count{};
    auto* methods = protocol_copyMethodDescriptionList(commands, required, YES, &count);
    uint32_t intercepted{};
    for (unsigned int i = 0; i < count; ++i) {
        const auto method = class_getInstanceMethod(encoder.driver, methods[i].name);
        if (method == nullptr)
            continue;
        const auto* types = method_getTypeEncoding(method);
        class_addMethod(encoder.witness, driver_selector(methods[i].name), method_getImplementation(method), types);
        class_addMethod(encoder.witness, methods[i].name, _objc_msgForward, types);
        ++intercepted;
    }
    free(methods);
    return intercepted;
}

} // namespace

metal_command_witness::metal_command_witness(MTL::CommandEncoder& encoder) : encoder_(&encoder) {
    static std::atomic_uint32_t witnesses{};
    const id object = (__bridge id)encoder_;
    const Class driver = object_getClass(object);
    driver_class_ = (__bridge void*)driver;
    const auto name = "KhaozCommandWitness" + std::to_string(witnesses++);
    const Class witness = objc_allocateClassPair(driver, name.c_str(), 0);
    const bool allocated = witness != nil;
    REQUIRE(allocated);
    Protocol* const commands = [object conformsToProtocol:@protocol(MTLRenderCommandEncoder)]
                                   ? @protocol(MTLRenderCommandEncoder)
                                   : @protocol(MTLComputeCommandEncoder);
    const encoder_classes classes{.driver = driver, .witness = witness};
    REQUIRE(intercept(classes, commands, YES) + intercept(classes, commands, NO) != 0);

    // A driver method can send the encoder another command, which the recorder did not record.
    auto* const recorded = &commands_;
    __block uint32_t depth = 0;
    const auto forward = imp_implementationWithBlock(^(__unsafe_unretained id self, NSInvocation* command) {
      if (depth++ == 0)
          ++*recorded;
      command.selector = driver_selector(command.selector);
      [command invokeWithTarget:self];
      --depth;
    });
    forward_ = forward;
    class_addMethod(witness, @selector(forwardInvocation:), forward, "v@:@");
    objc_registerClassPair(witness);
    object_setClass(object, witness);
}

metal_command_witness::~metal_command_witness() {
    const id object = (__bridge id)encoder_;
    const Class witness = object_getClass(object);
    object_setClass(object, (__bridge Class)driver_class_);
    objc_disposeClassPair(witness);
    imp_removeBlock(forward_);
}

} // namespace khaoz::gpu::test
