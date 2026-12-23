#include "gpu_test_device.hpp"

#include <array>
#include <cstring>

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
    const auto check_description =
        [&]<class T>(const char* name, khaoz_status(KHAOZ_CALL* invoke)(khaoz_gpu_handle, T*, khaoz_gpu_refusal*),
                     bool clear_on_unsupported = false) {
            CAPTURE(name);
            T output{};
            std::memset(&output, 0xa5, sizeof(output));
            if constexpr (requires {
                              output.size;
                              output.version;
                          }) {
                output.size = sizeof(output);
                output.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
            }
            std::array<unsigned char, sizeof(output)> expected_output{};
            if (!clear_on_unsupported || expected.reason != KHAOZ_GPU_REASON_UNSUPPORTED)
                std::memcpy(expected_output.data(), &output, sizeof(output));
            check(name, invoke(owner, &output, &refusal));
            const bool matches = std::memcmp(&output, expected_output.data(), sizeof(output)) == 0;
            CHECK(matches);
        };
    const auto check_created = [&](const char* name, auto invoke, auto... inputs) {
        CAPTURE(name);
        constexpr khaoz_gpu_handle previous{123};
        auto output = previous;
        check(name, invoke(owner, inputs..., &output, &refusal));
        CHECK(output == (expected.reason == KHAOZ_GPU_REASON_UNSUPPORTED ? 0 : previous));
    };
    const auto check_completion = [&](const char* name, auto invoke, auto... inputs) {
        CAPTURE(name);
        uint32_t output{1};
        check(name, invoke(owner, inputs..., &output, &refusal));
        CHECK(output == 0);
    };
    const auto check_mapping = [&](khaoz_gpu_handle fence) {
        CAPTURE(fence);
        int previous{};
        khaoz_gpu_texture_mapping output{&previous, 11, 22};
        check("texture_try_map", khaoz_gpu_texture_try_map(owner, 0, fence, KHAOZ_GPU_MAP_READ, &output, &refusal));
        CHECK(output.data == nullptr);
        CHECK(output.row_pitch == 0);
        CHECK(output.size_bytes == 0);
    };
    constexpr khaoz_gpu_handle child{};
    const bool verify_lifecycle = expected.reason != KHAOZ_GPU_REASON_UNSUPPORTED;

#define CHECK_LEGACY(name, ...) check(#name, khaoz_gpu_##name(owner, __VA_ARGS__, &refusal))

    check_description("device_describe", khaoz_gpu_device_describe);
    check_description("device_describe_v2", khaoz_gpu_device_describe_v2);
    check_description("device_describe_diagnostics", khaoz_gpu_device_describe_diagnostics);
    check_description(
        "device_read_pipeline_cache",
        +[](khaoz_gpu_handle device, khaoz_gpu_pipeline_cache_info* info, khaoz_gpu_refusal* details) {
            return khaoz_gpu_device_read_pipeline_cache(device, nullptr, 0, info, details);
        });
    CHECK_LEGACY(device_seed_pipeline_cache, nullptr, 0);
    check_description("device_read_counters", khaoz_gpu_device_read_counters, true);
    if (verify_lifecycle) {
        for (const auto timeout : {uint64_t{0}, forever}) {
            CAPTURE(timeout);
            check_completion("device_wait", khaoz_gpu_device_wait, timeout);
        }
        CHECK_LEGACY(resource_destroy, child);
        check_created("buffer_create", khaoz_gpu_buffer_create, nullptr);
        CHECK_LEGACY(buffer_update, child, 0, nullptr, 0);
        int previous{};
        void* data{&previous};
        CHECK_LEGACY(buffer_map, child, KHAOZ_GPU_MAP_READ, &data);
        CHECK(data == nullptr);
        CHECK_LEGACY(buffer_unmap, child);
        check_completion("buffer_try_read", khaoz_gpu_buffer_try_read, child, 0, 0, nullptr, 0);
    }
    check_created("texture_create", khaoz_gpu_texture_create, nullptr);
    CHECK_LEGACY(texture_update, child, nullptr, nullptr, 0);
    check_mapping(0);
    check_mapping(1);
    CHECK_LEGACY(texture_unmap, child);
    check_created("sampler_create", khaoz_gpu_sampler_create, nullptr);
    check_created("shader_program_create", khaoz_gpu_shader_program_create, nullptr);
    check_created("resource_layout_create", khaoz_gpu_resource_layout_create, nullptr);
    check_created("resource_set_create", khaoz_gpu_resource_set_create, nullptr);
    check_created("graphics_pipeline_create", khaoz_gpu_graphics_pipeline_create, nullptr);
    check_created("graphics_pipeline_create_v2", khaoz_gpu_graphics_pipeline_create_v2, nullptr, nullptr);
    check_created("framebuffer_create", khaoz_gpu_framebuffer_create, nullptr);
    if (verify_lifecycle) {
        check_created("commands_create", khaoz_gpu_commands_create);
        CHECK_LEGACY(commands_begin, child);
        CHECK_LEGACY(commands_end, child);
        CHECK_LEGACY(commands_require_recording, child);
        CHECK_LEGACY(commands_update_buffer, child, child, 0, nullptr, 0);
        CHECK_LEGACY(commands_copy_buffer, child, child, 0, child, 0, 0);
    }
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
    if (verify_lifecycle) {
        CHECK_LEGACY(submit, child, nullptr, 0);
        check_created("fence_create", khaoz_gpu_fence_create);
        check_completion("fence_signaled", khaoz_gpu_fence_signaled, child);
        CHECK_LEGACY(fence_reset, child);
    }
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
        SUBCASE("support probe") { request.legacy.validation = abi_u32(KHAOZ_GPU_VALIDATION_PROBE); }
        metal_device device(request);
        auto info = record<khaoz_gpu_device_info_v3>();
        ok(khaoz_gpu_device_describe_v3(device.id, &info, nullptr));
        CHECK(info.legacy.adapter_name[0] != '\0');
        CHECK(info.legacy.software_adapter == 0);
        CHECK(info.legacy.validation_armed == 0);
        CHECK(info.legacy.validation_errors == 0);
        CHECK(info.legacy.device_lost == 0);
        CHECK(info.legacy.sampler_anisotropy == 1);
        CHECK(info.legacy.sampler_lod_bias == 0);
        CHECK(info.legacy.shader_float_controls == 0);
        CHECK(info.legacy.color_attachment_formats == 0);
        CHECK(info.legacy.sampled_color_attachment_formats == 0);
        CHECK(info.legacy.depth_attachment_formats == 0);
        CHECK(info.legacy.sampled_depth_attachment_formats == 0);
        CHECK(info.legacy.max_color_attachments >= 1);
        CHECK(info.legacy.max_render_texture_dimension >= 4);
        CHECK(info.max_fragment_storage_buffers >= 3);
        CHECK(info.max_storage_buffer_range_bytes == 0);
        CHECK((info.features & ~abi_u32(KHAOZ_GPU_FEATURE_TIMESTAMPS)) ==
              (abi_u32(KHAOZ_GPU_FEATURE_COMPLETION_FENCES) | abi_u32(KHAOZ_GPU_FEATURE_SHADOW_MAPS) |
               abi_u32(KHAOZ_GPU_FEATURE_COMPUTE)));
        CHECK((info.sample_count_mask & 5u) == 5u);
        CHECK(info.timestamp_valid_bits == ((info.features & abi_u32(KHAOZ_GPU_FEATURE_TIMESTAMPS)) != 0 ? 64 : 0));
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
        khaoz_gpu_handle output{123};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_shader_program_create(device.id, nullptr, &output, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_UNSUPPORTED));
        CHECK(refusal.subject == device.id);
        CHECK(output == 0);

        auto counters = record<khaoz_gpu_device_counters>();
        counters.drain_count = 17;
        CHECK(khaoz_gpu_device_read_counters(device.id, &counters, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_UNSUPPORTED));
        CHECK(refusal.subject == device.id);
        const khaoz_gpu_device_counters cleared{};
        CHECK(std::memcmp(&counters, &cleared, sizeof(counters)) == 0);

        auto short_output = record<khaoz_gpu_device_counters>();
        short_output.size = sizeof(uint32_t);
        short_output.drain_count = 17;
        CHECK(khaoz_gpu_device_read_counters(device.id, &short_output, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_UNSUPPORTED));
        CHECK(refusal.subject == device.id);
        CHECK(short_output.size == sizeof(uint32_t));
        CHECK(short_output.drain_count == 17);
        device.close();
    }

    TEST_CASE("MetalDeviceFreezesCompilerMetadataAndRefusesRuntimeCapture") {
        auto request = metal_request();
        request.diagnostic_features = KHAOZ_GPU_DIAGNOSTIC_COMPILER_METADATA;
        {
            metal_device device(request);
            device.close();
        }
        request.diagnostic_features |= KHAOZ_GPU_DIAGNOSTIC_RUNTIME_INVOCATIONS;
        khaoz_gpu_handle token{123};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_device_create_v2(&request, &token, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DIAGNOSTICS_UNAVAILABLE));
        CHECK(refusal.binding == abi_u32(KHAOZ_GPU_DIAGNOSTIC_BACKEND_UNAVAILABLE));
        CHECK(refusal.invalid_value == request.diagnostic_features);
        CHECK(token == 0);
    }

    TEST_CASE("MetalDeviceRefusesPerDeviceValidation") {
        auto request = metal_request();
        SUBCASE("on") { request.legacy.validation = abi_u32(KHAOZ_GPU_VALIDATION_ON); }
        SUBCASE("strict") { request.legacy.validation = abi_u32(KHAOZ_GPU_VALIDATION_STRICT); }
        SUBCASE("synchronization") { request.legacy.validation = abi_u32(KHAOZ_GPU_VALIDATION_SYNC); }
        khaoz_gpu_handle token{123};
        khaoz_gpu_refusal refusal{};
        const auto status = khaoz_gpu_device_create_v2(&request, &token, &refusal);
        CHECK(status == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_VALIDATION));
        CHECK(token == 0);
        if (status == KHAOZ_OK)
            khaoz_gpu_device_destroy(token, nullptr);
    }

    TEST_CASE("MetalDeviceRefusesAnAdapterSelectorWithoutCallingIt") {
        auto request = metal_request();
        bool selector_invoked{};
        request.legacy.selection_context = &selector_invoked;
        request.legacy.select_adapter = [](const khaoz_gpu_adapter*, uint32_t, void* context) -> int32_t {
            *static_cast<bool*>(context) = true;
            return 0;
        };
        khaoz_gpu_handle token{123};
        khaoz_gpu_refusal refusal{};
        const auto status = khaoz_gpu_device_create_v2(&request, &token, &refusal);
        CHECK(status == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_ADAPTER));
        CHECK(token == 0);
        CHECK_FALSE(selector_invoked);
        if (status == KHAOZ_OK)
            khaoz_gpu_device_destroy(token, nullptr);
    }
}
#endif
