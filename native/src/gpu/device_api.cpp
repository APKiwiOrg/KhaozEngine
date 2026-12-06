#include "device_open.hpp"
#include "dispatch.hpp"

#include <cstring>

using namespace khaoz::gpu;

namespace {

struct device_creation {
    const khaoz_gpu_device_desc& desc;
    uint32_t frames_in_flight;
};

device_creation creation_request(const khaoz_gpu_device_desc* input) {
    uint32_t size{};
    if (input != nullptr)
        std::memcpy(&size, input, sizeof(size));
    if (size != sizeof(khaoz_gpu_device_desc_v2))
        return {descriptor(input), default_frames_in_flight};

    if (input->version != KHAOZ_GPU_DESCRIPTOR_VERSION)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_DESCRIPTOR, "Invalid GPU device descriptor version");
    khaoz_gpu_device_desc_v2 extended{};
    std::memcpy(&extended, input, sizeof(extended));
    if (!valid_frames_in_flight(extended.frames_in_flight) || extended.reserved != 0)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "Invalid GPU device frame settings");
    return {*input, extended.frames_in_flight};
}

} // namespace

khaoz_gpu_handle khaoz::gpu::unavailable_metal_device(const khaoz_gpu_device_desc&, device_open_options) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_BACKEND_UNAVAILABLE);
    details.invalid_value = abi_u32(KHAOZ_GPU_BACKEND_METAL);
    throw refusal_error{KHAOZ_ERROR_UNSUPPORTED, details, "The selected GPU backend is unavailable"};
}

khaoz_status KHAOZ_CALL khaoz_gpu_device_create(const khaoz_gpu_device_desc* desc, khaoz_gpu_handle* id,
                                                khaoz_gpu_refusal* refusal) {
    return call(refusal, [&] {
        output(id) = 0;
        const auto [request, frames_in_flight] = creation_request(desc);
        *id = khaoz::vulkan::open_gpu_device(request, {.frames_in_flight = frames_in_flight});
    });
}

device_open_options khaoz::gpu::validated_device_options(const khaoz_gpu_device_diagnostic_desc& request) {
    auto features = abi_u32(KHAOZ_GPU_DIAGNOSTIC_COMPILER_METADATA) | abi_u32(KHAOZ_GPU_DIAGNOSTIC_RUNTIME_INVOCATIONS);
    if (request.backend == abi_u32(KHAOZ_GPU_BACKEND_METAL))
        features |= abi_u32(KHAOZ_GPU_DIAGNOSTIC_METAL_EXPLICIT_SETTINGS);
    if (request.legacy.validation > abi_u32(KHAOZ_GPU_VALIDATION_PROBE) ||
        request.backend > abi_u32(KHAOZ_GPU_BACKEND_METAL) || (request.diagnostic_features & ~features) != 0)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "Invalid diagnostic device options");
    const auto frames_in_flight = request.frames_in_flight == 0 ? default_frames_in_flight : request.frames_in_flight;
    if (!valid_frames_in_flight(frames_in_flight))
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "Invalid GPU device frame settings");
    return {frames_in_flight, request.diagnostic_features};
}

khaoz_status khaoz::gpu::create_device_v2(const khaoz_gpu_device_diagnostic_desc* input, khaoz_gpu_handle* id,
                                          khaoz_gpu_refusal* refusal, device_creator open_metal) noexcept {
    return call(refusal, [&] {
        const auto& request = descriptor(input);
        static_cast<void>(descriptor(&request.legacy));
        auto& token = output(id);
        token = 0;
        const auto options = validated_device_options(request);
        token = request.backend == abi_u32(KHAOZ_GPU_BACKEND_VULKAN)
                    ? khaoz::vulkan::open_gpu_device(request.legacy, options)
                    : open_metal(request.legacy, options);
    });
}

khaoz_status KHAOZ_CALL khaoz_gpu_device_create_v2(const khaoz_gpu_device_diagnostic_desc* input, khaoz_gpu_handle* id,
                                                   khaoz_gpu_refusal* refusal) {
#if defined(__APPLE__)
    return create_device_v2(input, id, refusal, khaoz::metal::open_gpu_device);
#else
    return create_device_v2(input, id, refusal, unavailable_metal_device);
#endif
}
