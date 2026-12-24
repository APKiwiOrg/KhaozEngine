#include "backend_device.hpp"
#include "device_loss.hpp"
#include "dispatch.hpp"
#include "validation_delivery.hpp"

namespace khaoz::gpu {
namespace {

bool color_image(const resolve_texture& texture) {
    constexpr auto non_color = abi_u32(KHAOZ_GPU_TEXTURE_STAGING) | abi_u32(KHAOZ_GPU_TEXTURE_DEPTH_STENCIL);
    return (texture.usage & non_color) == 0;
}

void require_resolvable(const resolve_textures& textures, khaoz_gpu_handle destination) {
    const auto& source = textures.source;
    const auto& target = textures.destination;
    if (source.samples <= 1 || target.samples != 1 || !color_image(source) || !color_image(target) ||
        (source.usage & abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET)) == 0 || source.width != target.width ||
        source.height != target.height || source.format != target.format) {
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RESOLVE_SHAPE,
               "A color resolve requires matching dimensions and formats and a single-sample destination", destination);
    }
}

} // namespace

void backend_device::require_resolve_recording(resolve_recording recording) { require_call(recording.owner); }

resolve_textures backend_device::inspect_resolve(resolve_recording recording, const khaoz_gpu_texture_resolve_desc&) {
    require_resolve_recording(recording);
    refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "Texture resolve is unavailable", recording.commands);
}

void backend_device::resolve(resolve_recording recording, const khaoz_gpu_texture_resolve_desc&) {
    require_call(recording.owner);
    refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "Texture resolve is unavailable", recording.commands);
}

} // namespace khaoz::gpu

// The device and command-list tokens occupy fixed positions in the C ABI.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_gpu_commands_resolve_texture(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                           const khaoz_gpu_texture_resolve_desc* input,
                                                           khaoz_gpu_refusal* refusal) {
    using namespace khaoz::gpu;
    return call(refusal, [&] {
        validation_delivery::require_outside(owner);
        const auto backend = registry().get<backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE);
        registry().inspect(owner, commands, KHAOZ_GPU_KIND_COMMANDS);
        const auto request = descriptor(input);
        if (request.preserve_source > 1) {
            khaoz_gpu_refusal details{};
            details.reason = abi_u32(KHAOZ_GPU_REASON_INVALID_ARGUMENT);
            details.subject = commands;
            details.invalid_value = request.preserve_source;
            throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details,
                                "Resolve source preservation must be zero or one"};
        }
        registry().inspect(owner, request.source, KHAOZ_GPU_KIND_TEXTURE);
        registry().inspect(owner, request.destination, KHAOZ_GPU_KIND_TEXTURE);
        const resolve_recording recording{owner, commands};
        const auto textures = backend->inspect_resolve(recording, request);
        // The shape refusal precedes the recording state, as it does on the managed control.
        require_resolvable(textures, request.destination);
        if (!textures.recording)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_NOT_RECORDING, "The command list is not recording",
                   commands);
        end_on_loss(owner, refusal, [&] { backend->resolve(recording, request); });
    });
}
