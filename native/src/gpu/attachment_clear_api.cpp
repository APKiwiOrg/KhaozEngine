#include "backend_device.hpp"
#include "dispatch.hpp"
#include "validation_delivery.hpp"

namespace khaoz::gpu {

khaoz_gpu_attachment_clear_state backend_device::read_attachment_clear_state(attachment_clear_target target) {
    require_call(target.owner);
    refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "Attachment clear state is unavailable",
           target.commands);
}

} // namespace khaoz::gpu

// The device and command-list tokens occupy fixed positions in the C ABI.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_gpu_commands_read_attachment_clear_state(khaoz_gpu_handle owner,
                                                                       khaoz_gpu_handle commands,
                                                                       khaoz_gpu_attachment_clear_state* state,
                                                                       khaoz_gpu_refusal* refusal) {
    using namespace khaoz::gpu;
    return call(refusal, [&] {
        validation_delivery::require_outside(owner);
        const auto backend = registry().get<backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE);
        registry().inspect(owner, commands, KHAOZ_GPU_KIND_COMMANDS);
        static_cast<void>(descriptor(state));
        *state = backend->read_attachment_clear_state({.owner = owner, .commands = commands});
    });
}
