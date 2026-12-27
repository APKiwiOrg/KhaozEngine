#pragma once

#include "khaoz/khaoz_gpu.h"

extern "C" KHAOZ_API khaoz_status KHAOZ_CALL khaoz_test_open_metal_layer(const khaoz_gpu_device_windowed_desc*,
                                                                         khaoz_gpu_handle*, khaoz_gpu_refusal*);

struct metal_test_present_receipt {
    uint64_t frame;
    uint64_t drawable;
    uint64_t writer;
    uint64_t reported_drawable;
    double presented_time;
    uint32_t render_completed;
    uint32_t present_buffer_completed;
    uint32_t presented_callback;
};

struct metal_test_drawable_binding {
    uint64_t drawable;
    uintptr_t queue;
};

extern "C" {
KHAOZ_API void* KHAOZ_CALL khaoz_test_metal_new_layer();
KHAOZ_API uint32_t KHAOZ_CALL khaoz_test_metal_hold_drawable_for_reuse(void* layer);
KHAOZ_API uint32_t KHAOZ_CALL khaoz_test_metal_supply_readable_drawable(void* layer);
KHAOZ_API uintptr_t KHAOZ_CALL khaoz_test_metal_acquired_drawable_texture(void* layer);
KHAOZ_API uint32_t KHAOZ_CALL khaoz_test_metal_trace_active_at_present(void* layer);
KHAOZ_API void KHAOZ_CALL khaoz_test_metal_on_before_present(void* layer, void(KHAOZ_CALL* callback)(void*),
                                                             void* context);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_test_metal_recording_buffer(khaoz_gpu_handle, khaoz_gpu_handle, uintptr_t*,
                                                                    khaoz_gpu_refusal*);
KHAOZ_API void* KHAOZ_CALL khaoz_test_metal_hold_present(void* layer);
KHAOZ_API void KHAOZ_CALL khaoz_test_metal_scheduled_present(void* layer, metal_test_drawable_binding*);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_test_open_metal_readback_layer(const khaoz_gpu_device_windowed_desc*,
                                                                       khaoz_gpu_handle*, khaoz_gpu_refusal*,
                                                                       uint32_t split);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_test_open_metal_window(const khaoz_gpu_device_windowed_desc*, khaoz_gpu_handle*,
                                                               khaoz_gpu_refusal*);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_test_metal_recorded_drawable(khaoz_gpu_handle, khaoz_gpu_handle,
                                                                     metal_test_drawable_binding*, khaoz_gpu_refusal*);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_test_metal_fence_value(khaoz_gpu_handle owner, khaoz_gpu_handle fence,
                                                               uint64_t*, khaoz_gpu_refusal*);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_test_metal_read_present(khaoz_gpu_handle, metal_test_present_receipt*,
                                                                khaoz_gpu_refusal*);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_test_metal_wait_present(khaoz_gpu_handle, khaoz_gpu_refusal*);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_test_metal_wait_writer(khaoz_gpu_handle, khaoz_gpu_refusal*);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_test_metal_copy_drawable(khaoz_gpu_handle, khaoz_gpu_handle, khaoz_gpu_handle,
                                                                 khaoz_gpu_refusal*);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_test_metal_hold_commands(khaoz_gpu_handle, khaoz_gpu_handle, void**,
                                                                 khaoz_gpu_refusal*);
KHAOZ_API void KHAOZ_CALL khaoz_test_metal_release_commands(void*);
KHAOZ_API void KHAOZ_CALL khaoz_test_metal_refuse_registry_detach();
KHAOZ_API void KHAOZ_CALL khaoz_test_metal_fault_device(khaoz_gpu_handle owner, int32_t code);
}

#ifdef __OBJC__
void khaoz_test_metal_before_present(void* layer, void (^callback)());
#endif

struct metal_test_close_result {
    khaoz_status close{};
    khaoz_status write{};
    khaoz_gpu_refusal refusal{};
};

metal_test_close_result khaoz_test_metal_close_before_drawable(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                               const khaoz_gpu_color_clear_desc& clear);
bool khaoz_test_metal_wait_while_present_held(khaoz_gpu_handle owner, void* gate);
bool khaoz_test_metal_wait_present_buffer(khaoz_gpu_handle owner);

void khaoz_test_metal_control_presented_handler(void* layer);
void* khaoz_test_metal_take_observed_drawable(void* layer);
void khaoz_test_metal_release_observed_drawable(void* drawable);
/// Gives the drawable's image back to the layer while the drawable itself stays alive.
void khaoz_test_metal_return_image(void* drawable);
struct metal_test_presented_callback {
    void* source;
    void* reported;
};
bool khaoz_test_metal_deliver_presented(metal_test_presented_callback);
