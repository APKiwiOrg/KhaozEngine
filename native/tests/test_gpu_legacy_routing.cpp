#include "gpu_test_device.hpp"

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;

namespace {

template <typename T> T record() {
    T result{};
    result.size = sizeof(result);
    result.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    return result;
}

struct legacy_route {
    khaoz_status status;
    khaoz_gpu_reason reason;
    khaoz_gpu_handle subject;
};

void check_legacy_routes(khaoz_gpu_handle owner, legacy_route expected) {
    khaoz_gpu_refusal refusal{};
    auto check = [&](const char* name, khaoz_status status) {
        CAPTURE(name);
        CHECK(status == expected.status);
        CHECK(refusal.reason == abi_u32(expected.reason));
        CHECK(refusal.subject == expected.subject);
    };
    khaoz_gpu_handle child{};
    uint32_t complete{};
    void* data{};
    khaoz_gpu_texture_mapping mapping{};
    khaoz_gpu_device_info info{};
    auto info_v2 = record<khaoz_gpu_device_info_v2>();
    auto diagnostics = record<khaoz_gpu_device_diagnostic_info>();

#define CHECK_LEGACY(name, ...) check(#name, khaoz_gpu_##name(owner, __VA_ARGS__, &refusal))
    CHECK_LEGACY(device_describe, &info);
    CHECK_LEGACY(device_describe_v2, &info_v2);
    CHECK_LEGACY(device_describe_diagnostics, &diagnostics);
    CHECK_LEGACY(device_wait, 0, &complete);
    CHECK_LEGACY(device_wait, forever, &complete);
    CHECK_LEGACY(resource_destroy, child);
    CHECK_LEGACY(buffer_create, nullptr, &child);
    CHECK_LEGACY(buffer_update, child, 0, nullptr, 0);
    CHECK_LEGACY(buffer_map, child, KHAOZ_GPU_MAP_READ, &data);
    CHECK_LEGACY(buffer_unmap, child);
    CHECK_LEGACY(buffer_try_read, child, 0, 0, nullptr, 0, &complete);
    CHECK_LEGACY(texture_create, nullptr, &child);
    CHECK_LEGACY(texture_update, child, nullptr, nullptr, 0);
    CHECK_LEGACY(texture_try_map, child, 0, KHAOZ_GPU_MAP_READ, &mapping);
    CHECK_LEGACY(texture_try_map, child, 1, KHAOZ_GPU_MAP_READ, &mapping);
    CHECK_LEGACY(texture_unmap, child);
    CHECK_LEGACY(sampler_create, nullptr, &child);
    CHECK_LEGACY(shader_program_create, nullptr, &child);
    CHECK_LEGACY(resource_layout_create, nullptr, &child);
    CHECK_LEGACY(resource_set_create, nullptr, &child);
    CHECK_LEGACY(graphics_pipeline_create, nullptr, &child);
    CHECK_LEGACY(graphics_pipeline_create_v2, nullptr, nullptr, &child);
    CHECK_LEGACY(framebuffer_create, nullptr, &child);
    CHECK_LEGACY(commands_create, &child);
    CHECK_LEGACY(commands_begin, child);
    CHECK_LEGACY(commands_end, child);
    CHECK_LEGACY(commands_require_recording, child);
    CHECK_LEGACY(commands_update_buffer, child, child, 0, nullptr, 0);
    CHECK_LEGACY(commands_copy_buffer, child, child, 0, child, 0, 0);
    CHECK_LEGACY(commands_copy_texture, child, child, child, nullptr);
    CHECK_LEGACY(commands_generate_mipmaps, child, child);
    CHECK_LEGACY(commands_set_framebuffer, child, child, nullptr);
    CHECK_LEGACY(commands_clear_color, child, nullptr);
    CHECK_LEGACY(commands_clear_depth, child, 0.0f);
    CHECK_LEGACY(commands_set_pipeline, child, child);
    CHECK_LEGACY(commands_set_graphics_resource_set, child, child, 0, 0);
    CHECK_LEGACY(commands_set_scissor, child, nullptr);
    CHECK_LEGACY(commands_set_full_scissor, child);
    CHECK_LEGACY(commands_set_vertex_buffer, child, child, 0, 0);
    CHECK_LEGACY(commands_set_index_buffer, child, child, 0, 0);
    CHECK_LEGACY(commands_draw, child, nullptr);
    CHECK_LEGACY(commands_draw_indexed, child, nullptr);
    CHECK_LEGACY(submit, child, nullptr, 0);
    CHECK_LEGACY(fence_create, &child);
    CHECK_LEGACY(fence_signaled, child, &complete);
    CHECK_LEGACY(fence_reset, child);
#undef CHECK_LEGACY
}

void check_destroy_refusal(khaoz_gpu_handle owner, legacy_route expected) {
    khaoz_gpu_refusal refusal{};
    CHECK(khaoz_gpu_device_destroy(owner, &refusal) == expected.status);
    CHECK(refusal.reason == abi_u32(expected.reason));
    CHECK(refusal.subject == expected.subject);
}

#if defined(__APPLE__)
khaoz_gpu_device_diagnostic_desc metal_request() {
    auto request = record<khaoz_gpu_device_diagnostic_desc>();
    request.legacy = record<khaoz_gpu_device_desc>();
    request.backend = abi_u32(KHAOZ_GPU_BACKEND_METAL);
    return request;
}

struct metal_device {
    khaoz_gpu_handle id{};

    explicit metal_device(const khaoz_gpu_device_diagnostic_desc& request) {
        ok(khaoz_gpu_device_create_v2(&request, &id, nullptr));
        REQUIRE(id != 0);
    }

    ~metal_device() {
        if (id != 0)
            khaoz_gpu_device_destroy(id, nullptr);
    }

    void close() {
        ok(khaoz_gpu_device_destroy(id, nullptr));
        id = 0;
    }
};
#endif

} // namespace

TEST_SUITE("GpuDevice") {
    TEST_CASE("LegacyRoutesRefuseDestroyedAndWrongKindOwners") {
        headless device;
        const auto child = device.fence();
        const legacy_route wrong_kind{KHAOZ_ERROR_WRONG_KIND, KHAOZ_GPU_REASON_KIND, child};
        check_legacy_routes(child, wrong_kind);
        check_destroy_refusal(child, wrong_kind);

        const auto token = device.id;
        device.verify_and_close();
        const legacy_route stale{KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, token};
        check_legacy_routes(token, stale);
        check_destroy_refusal(token, stale);
    }
}

#if defined(__APPLE__)
TEST_SUITE("GpuMetal") {
    TEST_CASE("MetalDeviceOpensHeadlesslyWithOnlyImplementedCapabilities") {
        auto request = metal_request();
        SUBCASE("default frame depth") {}
        SUBCASE("explicit frame depth") { request.frames_in_flight = 16; }
        metal_device device(request);
        auto info = record<khaoz_gpu_device_info_v3>();
        ok(khaoz_gpu_device_describe_v3(device.id, &info, nullptr));
        CHECK(info.legacy.adapter_name[0] != '\0');
        CHECK(info.legacy.software_adapter == 0);
        CHECK(info.legacy.validation_armed == 0);
        CHECK(info.legacy.validation_errors == 0);
        CHECK(info.legacy.device_lost == 0);
        CHECK(info.legacy.sampler_anisotropy == 0);
        CHECK(info.legacy.sampler_lod_bias == 0);
        CHECK(info.legacy.shader_float_controls == 0);
        CHECK(info.legacy.color_attachment_formats == 0);
        CHECK(info.legacy.sampled_color_attachment_formats == 0);
        CHECK(info.legacy.depth_attachment_formats == 0);
        CHECK(info.legacy.sampled_depth_attachment_formats == 0);
        CHECK(info.legacy.max_color_attachments == 0);
        CHECK(info.legacy.max_render_texture_dimension == 0);
        CHECK(info.max_fragment_storage_buffers == 0);
        CHECK(info.max_storage_buffer_range_bytes == 0);
        CHECK(info.features == 0);
        CHECK(info.sample_count_mask == 0);
        CHECK(info.timestamp_valid_bits == 0);
        CHECK(info.timestamp_period_bits == 0);
        CHECK(info.diagnostics_available == 0);
        CHECK(info.storage_texture_formats == 0);
        for (const auto& sample_counts : info.attachment_samples) {
            CHECK(sample_counts.color == 0);
            CHECK(sample_counts.sampled_color == 0);
            CHECK(sample_counts.depth == 0);
            CHECK(sample_counts.sampled_depth == 0);
        }

        const auto token = device.id;
        device.close();
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_device_describe_v3(token, &info, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_STALE));
        CHECK(refusal.subject == token);
    }

    TEST_CASE("MetalLegacyRoutesRefuseUnsupportedOperations") {
        metal_device device(metal_request());
        check_legacy_routes(device.id, {KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, device.id});
        device.close();
    }

    TEST_CASE("MetalDeviceRefusesFrozenDiagnosticRequests") {
        auto request = metal_request();
        SUBCASE("compiler metadata") { request.diagnostic_features = KHAOZ_GPU_DIAGNOSTIC_COMPILER_METADATA; }
        SUBCASE("runtime invocations") { request.diagnostic_features = KHAOZ_GPU_DIAGNOSTIC_RUNTIME_INVOCATIONS; }
        khaoz_gpu_handle token{123};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_device_create_v2(&request, &token, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DIAGNOSTICS_UNAVAILABLE));
        CHECK(refusal.binding == abi_u32(KHAOZ_GPU_DIAGNOSTIC_BACKEND_UNAVAILABLE));
        CHECK(refusal.invalid_value == request.diagnostic_features);
        CHECK(token == 0);
    }
}
#endif
