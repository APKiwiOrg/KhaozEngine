#include "metal_window_fixture.hpp"

#include "gpu/metal/api.hpp"
#include "gpu_registry_test_access.hpp"

#include <bit>

using namespace khaoz::gpu;
using namespace khaoz::metal;

khaoz_status KHAOZ_CALL khaoz_test_metal_recording_buffer(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                          uintptr_t* buffer, khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto&) {
        const auto& work = list_for(owner, commands)->require_recording(commands);
        output(buffer) = std::bit_cast<uintptr_t>(work.commands.get());
    });
}

khaoz_status KHAOZ_CALL khaoz_test_metal_recorded_drawable(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                           metal_test_drawable_binding* binding,
                                                           khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto&) {
        const auto list = list_for(owner, commands);
        auto& work = list->require_recording(commands);
        output(binding) = {work.frame_drawable_id, std::bit_cast<uintptr_t>(work.buffer().commandQueue())};
    });
}

khaoz_status KHAOZ_CALL khaoz_test_metal_fence_value(khaoz_gpu_handle owner, khaoz_gpu_handle fence, uint64_t* result,
                                                     khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto&) { output(result) = fence_for(owner, fence)->target.load(); });
}

khaoz_status KHAOZ_CALL khaoz_test_metal_read_present(khaoz_gpu_handle owner, metal_test_present_receipt* result,
                                                      khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device) {
        auto& record = output(result);
        record = {};
        const auto receipt = device.latest_present();
        if (!receipt)
            return;
        record.frame = receipt->sequence;
        record.drawable = receipt->drawable_id;
        record.writer = receipt->writer.value;
        record.render_completed = receipt->writer.completion->ready();
        record.present_buffer_completed = receipt->buffer_completed.ready();
        record.presented_callback = receipt->presented_callback.load(std::memory_order_acquire);
        if (record.presented_callback != 0) {
            record.reported_drawable = receipt->reported_drawable_id.load(std::memory_order_relaxed);
            record.presented_time = receipt->presented_time.load(std::memory_order_relaxed);
        }
    });
}

khaoz_status KHAOZ_CALL khaoz_test_metal_wait_present(khaoz_gpu_handle owner, khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device) {
        const auto receipt = device.latest_present();
        if (!receipt)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_DEVICE_STATE, "The fixture has no pending present",
                   owner);
        static_cast<void>(receipt->buffer_completed.wait(DISPATCH_TIME_FOREVER));
        device.route().require_live();
    });
}

khaoz_status KHAOZ_CALL khaoz_test_metal_wait_writer(khaoz_gpu_handle owner, khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device) {
        const auto receipt = device.latest_present();
        if (!receipt)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_DEVICE_STATE, "The fixture has no present writer",
                   owner);
        static_cast<void>(receipt->writer.completion->wait(DISPATCH_TIME_FOREVER));
        device.route().require_live();
    });
}

// The fixture ABI passes the three managed resource handles directly.
// NOLINTBEGIN(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_test_metal_copy_drawable(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                       khaoz_gpu_handle target_id, khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device) {
        auto& work = list_for(owner, commands)->require_recording(commands);
        if (!work.window_target || device.read_presentation(owner).sequence != work.frame_sequence)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_SWAPCHAIN_NOT_BOUND,
                   "The fixture needs an open recording with the current drawable", commands);
        const auto& frame = *work.window_target;
        const auto& image = frame.colors.front()->image;
        if (image->isFramebufferOnly())
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_SWAPCHAIN_NOT_COPYABLE,
                   "The fixture drawable must be copyable", commands);
        const auto target = buffer_for(owner, target_id);
        const uint64_t pitch = round_up(uint64_t{frame.width} * 4, 256);
        const buffer_use use{target_id, target, {0, pitch * frame.height}};
        require_range(target->logical_size, {0, static_cast<uint32_t>(use.window.length)}, target_id);
        {
            const std::lock_guard lock(device.state());
            require_gpu_access(use);
        }
        work.uses.reserve(work.uses.size() + 1);
        work.finish();
        const auto encoder = work.open_blit();
        encoder->copyFromTexture(image.get(), 0, 0, {0, 0, 0}, {frame.width, frame.height, 1}, target->storage.get(), 0,
                                 pitch, pitch * frame.height);
        encoder->endEncoding();
        work.uses.push_back(use);
    });
}

void KHAOZ_CALL khaoz_test_metal_refuse_registry_detach() { registry_test_access::fail_next_owned_reserve(registry()); }

void KHAOZ_CALL khaoz_test_metal_fault_device(khaoz_gpu_handle owner, int32_t code) {
    device_for(owner)->route().publish(code);
}

// NOLINTEND(bugprone-easily-swappable-parameters)

khaoz_status KHAOZ_CALL khaoz_test_metal_hold_commands(khaoz_gpu_handle owner, khaoz_gpu_handle commands, void** gate,
                                                       khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device) {
        auto& token = output(gate);
        token = nullptr;
        auto& work = list_for(owner, commands)->require_recording(commands);
        auto event = NS::TransferPtr(device.adapter().newSharedEvent());
        if (!event)
            refuse(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_DRIVER, "The Metal fixture could not open a shared event");
        work.finish();
        work.buffer().encodeWait(event.get(), 1);
        token = event.get();
        event.detach();
    });
}

void KHAOZ_CALL khaoz_test_metal_release_commands(void* gate) {
    const auto event = NS::TransferPtr(static_cast<MTL::SharedEvent*>(gate));
    event->setSignaledValue(1);
}
