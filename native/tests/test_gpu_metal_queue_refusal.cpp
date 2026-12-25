#include "gpu_metal_fixture.hpp"

#include <Metal/Metal.hpp>
#include <objc/runtime.h>

#include <string_view>

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;

namespace {

class refused_command_queues {
  public:
    refused_command_queues() {
        const auto device = NS::TransferPtr(MTL::CreateSystemDefaultDevice());
        method_ = class_getInstanceMethod(object_getClass(static_cast<id>(device.get())),
                                          sel_registerName("newCommandQueueWithMaxCommandBufferCount:"));
        REQUIRE(method_ != nullptr);
        void* const refuse = ^id(id, NS::UInteger) {
          return nullptr;
        };
        driver_ = method_setImplementation(method_, imp_implementationWithBlock(static_cast<id>(refuse)));
    }

    ~refused_command_queues() { imp_removeBlock(method_setImplementation(method_, driver_)); }

    refused_command_queues(const refused_command_queues&) = delete;
    refused_command_queues& operator=(const refused_command_queues&) = delete;

  private:
    Method method_{};
    IMP driver_{};
};

} // namespace

TEST_SUITE("GpuMetal") {
    TEST_CASE("MetalQueueRefusalNamesItsDevice") {
        auto request = record<khaoz_gpu_device_diagnostic_desc>();
        request.legacy = record<khaoz_gpu_device_desc>();
        request.backend = abi_u32(KHAOZ_GPU_BACKEND_METAL);
        khaoz_gpu_refusal refusal{};
        {
            const refused_command_queues refused;
            khaoz_gpu_handle token{};
            CHECK(khaoz_gpu_device_create_v2(&request, &token, &refusal) == KHAOZ_ERROR_INTERNAL);
            CHECK(token == 0);
        }
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DRIVER));

        const metal_fixture device;
        auto info = record<khaoz_gpu_device_info_v3>();
        ok(khaoz_gpu_device_describe_v3(device.owner, &info, nullptr));
        REQUIRE(refusal.device_name != nullptr);
        CHECK(std::string_view{refusal.device_name} == info.legacy.adapter_name);
    }
}
