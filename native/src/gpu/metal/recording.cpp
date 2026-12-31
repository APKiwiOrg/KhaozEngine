#include "device.hpp"

#include <algorithm>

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

recording::recording(device& owner, const std::shared_ptr<command_slots>& slots, khaoz_gpu_handle list)
    : owner_(owner), command_id(list), slot(std::make_shared<command_slot>(slots, list)), lifetime(slot) {}

recording::~recording() { buffer_uploads.recycle(*owner_.upload_pool_); }

upload_pool::slice recording::stage_upload(const buffer_use& transfer) {
    return buffer_uploads.take(*owner_.upload_pool_, {transfer.window.length, 4}, [&](uint64_t size) {
        auto storage = allocate_shared(owner_.adapter(), size);
        if (storage->contents() == nullptr)
            gpu::refuse(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_DRIVER, "A Metal upload buffer has no CPU address",
                        transfer.id);
        return upload_buffer{std::move(storage), {owner_.memory(), {.capacity = size}}};
    });
}

void recording::allocate(MTL::CommandQueue& queue, window_trace::buffer_ticket ticket, bool retains_resources) {
    commands = NS::RetainPtr(retains_resources ? queue.commandBuffer() : queue.commandBufferWithUnretainedReferences());
    if (!commands)
        gpu::refuse_driver(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_DRIVER, "Could not allocate a Metal command buffer",
                           0, "commandBuffer");
    trace_buffer_ = std::move(ticket);
}

MTL::CommandBuffer& recording::buffer() {
    if (!commands)
        owner_.allocate_recording(*this);
    return *commands.get();
}

void recording::swap_buffer(recording& other) noexcept {
    std::swap(commands, other.commands);
    std::swap(buffer_uploads, other.buffer_uploads);
    std::swap(slot, other.slot);
    std::swap(trace_buffer_, other.trace_buffer_);
}

void recording::close_encoders() noexcept {
    compute.close();
    render.pass.close();
}

void recording::finish() {
    compute.close();
    render.pass.finish(*this);
}

NS::SharedPtr<MTL::BlitCommandEncoder> recording::open_blit() {
    close_encoders();
    const auto encoder = NS::RetainPtr(buffer().blitCommandEncoder());
    if (!encoder)
        gpu::refuse_driver(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_DRIVER, "Could not open a Metal blit encoder", 0,
                           "blitCommandEncoder");
    encoded = true;
    return encoder;
}

void recording::reserve_uses(std::size_t count) {
    const auto needed = uses.size() + count;
    // libc++ reserves exactly what it is asked for, so asking per draw moves the whole list per draw.
    if (needed > uses.capacity())
        uses.reserve(std::max(needed, uses.capacity() * 2));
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
