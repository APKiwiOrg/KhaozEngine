#include "gpu_test_device.hpp"

#ifdef __APPLE__
#include "gpu_metal_fixture.hpp"
#endif

namespace {
using namespace khaoz::gpu;
using namespace khaoz::gpu::test;

void check_backend(khaoz_gpu_handle owner, khaoz_gpu_backend expected) {
    khaoz_gpu_device_info_v4 description{};
    description.size = sizeof(description);
    description.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    description.backend = 0xffffffffu;
    ok(khaoz_gpu_device_describe_v4(owner, &description, nullptr));
    CHECK(description.backend == abi_u32(expected));
    CHECK(description.capabilities.size == sizeof(khaoz_gpu_device_info_v3));
    CHECK(description.capabilities.version == KHAOZ_GPU_DESCRIPTOR_VERSION);
    CHECK(description.capabilities.legacy.adapter_name[0] != '\0');
}
} // namespace

TEST_SUITE("GpuDevice") {
    TEST_CASE("DeviceDescriptionReportsVulkanBackend") {
        headless device;
        check_backend(device.id, KHAOZ_GPU_BACKEND_VULKAN);
        device.verify_and_close();
    }
}

#ifdef __APPLE__
TEST_SUITE("GpuMetal") {
    TEST_CASE("DeviceDescriptionReportsMetalBackend") {
        metal_fixture device;
        check_backend(device.owner, KHAOZ_GPU_BACKEND_METAL);
    }
}
#endif
