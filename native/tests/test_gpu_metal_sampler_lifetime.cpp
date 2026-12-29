#include "gpu/metal/api.hpp"
#include "gpu_metal_fixture.hpp"

#include <memory>

namespace {

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;

std::weak_ptr<khaoz::metal::sampler> create_sampler(khaoz_gpu_handle owner, khaoz_gpu_sampler_filter filter) {
    auto description = record<khaoz_gpu_sampler_desc>();
    description.filter = abi_u32(filter);
    description.address_u = description.address_v = description.address_w = abi_u32(KHAOZ_GPU_ADDRESS_CLAMP);

    khaoz_gpu_handle handle{};
    ok(khaoz_gpu_sampler_create(owner, &description, &handle, nullptr));
    return registry().get<khaoz::metal::sampler>(owner, handle, KHAOZ_GPU_KIND_SAMPLER);
}

} // namespace

TEST_SUITE("GpuMetal") {
    TEST_CASE("MetalDeviceTeardownReleasesPointAndLinearSamplers") {
        metal_fixture device;
        auto point = create_sampler(device.owner, KHAOZ_GPU_FILTER_POINT);
        auto linear = create_sampler(device.owner, KHAOZ_GPU_FILTER_LINEAR);
        REQUIRE_FALSE(point.expired());
        REQUIRE_FALSE(linear.expired());

        ok(khaoz_gpu_device_destroy(device.owner, nullptr));
        device.owner = 0;
        CHECK(point.expired());
        CHECK(linear.expired());
    }
}
