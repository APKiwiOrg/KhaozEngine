#include "recording.hpp"

namespace khaoz::metal {

void command_slots::acquire(khaoz_gpu_handle list) {
    auto used = used_.load();
    while (used < limit) {
        if (used_.compare_exchange_weak(used, used + 1))
            return;
    }
    khaoz_gpu_refusal details{};
    details.reason = gpu::abi_u32(KHAOZ_GPU_REASON_DEVICE_STATE);
    details.subject = list;
    details.expected_kind = gpu::abi_u32(KHAOZ_GPU_KIND_COMMANDS);
    details.limit = limit;
    throw gpu::refusal_error{KHAOZ_ERROR_FAULTED, details, "All Metal command-buffer slots are occupied"};
}

command_slot::command_slot(std::shared_ptr<command_slots> slots, khaoz_gpu_handle list) : slots_(std::move(slots)) {
    slots_->acquire(list);
}

void command_slot::release() noexcept {
    if (slots_) {
        slots_->release();
        slots_.reset();
    }
}

recording::recording(MTL::CommandQueue& queue, const std::shared_ptr<command_slots>& slots, khaoz_gpu_handle list,
                     bool retains_resources)
    : command_id(list), slot(std::make_shared<command_slot>(slots, list)),
      commands(
          NS::RetainPtr(retains_resources ? queue.commandBuffer() : queue.commandBufferWithUnretainedReferences())) {
    if (!commands)
        gpu::refuse_driver(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_DRIVER, "Could not allocate a Metal command buffer",
                           0, "commandBuffer");
}

void recording::close_encoders() noexcept {
    compute.close();
    render.pass.close();
}

void recording::finish() {
    compute.close();
    render.pass.finish(*commands.get());
}

NS::SharedPtr<MTL::BlitCommandEncoder> recording::open_blit() {
    close_encoders();
    const auto encoder = NS::RetainPtr(commands->blitCommandEncoder());
    if (!encoder)
        gpu::refuse_driver(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_DRIVER, "Could not open a Metal blit encoder", 0,
                           "blitCommandEncoder");
    encoded = true;
    return encoder;
}

void recording::copy(MTL::Buffer& source, uint64_t source_offset, MTL::Buffer& target, byte_range window) {
    const auto encoder = open_blit();
    encoder->copyFromBuffer(&source, source_offset, &target, window.offset, window.length);
    encoder->endEncoding();
}

recording& command_list::require_recording(khaoz_gpu_handle id) const {
    if (!work || work->sealed)
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_NOT_RECORDING,
                    "The Metal command list is not recording", id);
    return *work;
}

void command_list::require_seal(khaoz_gpu_handle id) const {
    if (!work || !work->sealed)
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_NOT_SEALED,
                    "The Metal command list has no sealed recording", id);
}

} // namespace khaoz::metal
