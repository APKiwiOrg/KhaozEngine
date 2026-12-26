#include "gpu_gapped_compute_shader_fixture.hpp"
#include "gpu_wait_control.hpp"

#include <array>
#include <cstring>
#include <span>
#include <string_view>

namespace {

using khaoz::gpu::abi_u32;
using namespace khaoz::gpu::test;

constexpr auto storage = KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_WRITE;
constexpr auto uniform = KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER;
constexpr uint32_t second_window = 256;
using value = std::array<uint32_t, 4>;
constexpr auto value_bytes = static_cast<uint32_t>(sizeof(value));

khaoz_gpu_handle layout_for(khaoz_gpu_handle owner, std::span<const khaoz_gpu_resource_layout_element> elements) {
    const khaoz_gpu_resource_layout_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, elements.data(),
                                              static_cast<uint32_t>(elements.size())};
    khaoz_gpu_handle result{};
    ok(khaoz_gpu_resource_layout_create(owner, &desc, &result, nullptr));
    return result;
}

struct buffer_slot {
    khaoz_gpu_handle layout;
    khaoz_gpu_handle buffer;
};

khaoz_gpu_handle set_for(khaoz_gpu_handle owner, buffer_slot slot) {
    const khaoz_gpu_resource_binding range{sizeof(range), KHAOZ_GPU_DESCRIPTOR_VERSION, slot.buffer, 0, value_bytes};
    const khaoz_gpu_resource_set_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, slot.layout, &range, 1};
    khaoz_gpu_handle result{};
    ok(khaoz_gpu_resource_set_create(owner, &desc, &result, nullptr));
    return result;
}

constexpr khaoz_gpu_shader_binding_v2 binding_at(uint32_t slot, khaoz_gpu_resource_kind kind) {
    return {sizeof(khaoz_gpu_shader_binding_v2),
            KHAOZ_GPU_DESCRIPTOR_VERSION,
            slot,
            0,
            abi_u32(kind),
            KHAOZ_GPU_SHADER_COMPUTE,
            slot,
            KHAOZ_GPU_METAL_NAMESPACE_BUFFER};
}

khaoz_gpu_handle pipeline_for(khaoz_gpu_handle owner, std::span<const khaoz_gpu_handle> layouts, bool has_middle) {
    const std::string_view entry = has_middle ? "filled" : "main";
    const khaoz_gpu_shader_payload shader{sizeof(shader),
                                          KHAOZ_GPU_DESCRIPTOR_VERSION,
                                          KHAOZ_GPU_SHADER_COMPUTE,
                                          KHAOZ_GPU_SHADER_PAYLOAD_SPIRV,
                                          gapped_compute_shader_words.data(),
                                          entry.data(),
                                          sizeof(gapped_compute_shader_words),
                                          static_cast<uint32_t>(entry.size()),
                                          0};
    const std::array bindings{binding_at(0, storage), binding_at(2, uniform), binding_at(1, storage)};
    const khaoz_gpu_compute_program_desc program{
        sizeof(program), KHAOZ_GPU_DESCRIPTOR_VERSION, &shader, bindings.data(), has_middle ? 3u : 2u, 1, 1, 1};
    khaoz_gpu_handle program_id{};
    ok(khaoz_gpu_compute_program_create(owner, &program, &program_id, nullptr));
    const khaoz_gpu_compute_pipeline_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, program_id, layouts.data(),
                                               static_cast<uint32_t>(layouts.size())};
    khaoz_gpu_handle result{};
    ok(khaoz_gpu_compute_pipeline_create(owner, &desc, &result, nullptr));
    return result;
}

khaoz_gpu_handle buffer_for(const headless& device, uint32_t bytes, khaoz_gpu_buffer_usage usage) {
    const khaoz_gpu_buffer_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, bytes, abi_u32(usage)};
    khaoz_gpu_handle result{};
    ok(khaoz_gpu_buffer_create(device.id, &desc, &result, nullptr));
    return result;
}

} // namespace

TEST_SUITE("GpuWait") {
    // Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2328
    TEST_CASE("DispatchIgnoresTheBoundSetInAnEmptyLayout") {
        const wait_control control;
        control.invoke(gpu_fixture_command::require_sync_validation);
        auto request = headless_request();
        request.validation = KHAOZ_GPU_VALIDATION_SYNC;
        headless device{request};
        const auto owner = device.id;
        const khaoz_gpu_resource_layout_element destination{sizeof(destination), KHAOZ_GPU_DESCRIPTOR_VERSION, storage,
                                                            KHAOZ_GPU_SHADER_COMPUTE, 0};
        const khaoz_gpu_resource_layout_element source{sizeof(source), KHAOZ_GPU_DESCRIPTOR_VERSION, uniform,
                                                       KHAOZ_GPU_SHADER_COMPUTE, 1};
        const auto output_layout = layout_for(owner, std::span(&destination, 1));
        const auto input_layout = layout_for(owner, std::span(&source, 1));
        const auto empty_layout = layout_for(owner, {});
        const std::array filled_layouts{output_layout, output_layout, input_layout};
        const std::array gapped_layouts{output_layout, empty_layout, input_layout};
        const auto filled = pipeline_for(owner, filled_layouts, true);
        const auto gapped = pipeline_for(owner, gapped_layouts, false);

        const auto first = device.buffer(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE);
        const auto middle = device.buffer(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE);
        const auto input = buffer_for(device, second_window + value_bytes, KHAOZ_GPU_BUFFER_UNIFORM);
        const auto readback = buffer_for(device, 4 * value_bytes, KHAOZ_GPU_BUFFER_STAGING);
        const auto input_set = set_for(owner, {input_layout, input});
        const auto commands = device.recording();
        const value initial{3, 5, 7, 11};
        const value shifted{13, 17, 19, 23};
        ok(khaoz_gpu_commands_update_buffer(owner, commands, input, 0, initial.data(), value_bytes, nullptr));
        ok(khaoz_gpu_commands_update_buffer(owner, commands, input, second_window, shifted.data(), value_bytes,
                                            nullptr));
        const auto bind = [&](uint32_t slot, khaoz_gpu_handle set, uint32_t offset = 0) {
            ok(khaoz_gpu_commands_set_compute_resource_set(owner, commands, set, slot, offset, nullptr));
        };
        const khaoz_gpu_dispatch_desc groups{sizeof(groups), KHAOZ_GPU_DESCRIPTOR_VERSION, 1, 1, 1};
        const auto dispatch = [&] { ok(khaoz_gpu_commands_dispatch(owner, commands, &groups, nullptr)); };
        const auto copy = [&](khaoz_gpu_handle buffer, uint32_t index) {
            ok(khaoz_gpu_commands_copy_buffer(owner, commands, buffer, 0, readback, index * value_bytes, value_bytes,
                                              nullptr));
        };

        ok(khaoz_gpu_commands_set_compute_pipeline(owner, commands, filled, nullptr));
        const auto middle_set = set_for(owner, {output_layout, middle});
        bind(0, middle_set);
        bind(2, input_set);
        khaoz_gpu_refusal refusal{};
        REQUIRE(khaoz_gpu_commands_dispatch(owner, commands, &groups, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_DRAW_SET_MISSING);
        CHECK(refusal.binding == 1u);
        bind(1, input_set);
        REQUIRE(khaoz_gpu_commands_dispatch(owner, commands, &groups, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_DRAW_SET_INCOMPATIBLE);
        CHECK(refusal.binding == 1u);
        bind(1, middle_set);
        dispatch();

        ok(khaoz_gpu_commands_set_compute_pipeline(owner, commands, gapped, nullptr));
        bind(0, set_for(owner, {output_layout, first}));
        bind(2, input_set, second_window);
        // The two separated binds and dispatch need no barrier for the skipped storage buffer's write.
        CHECK(control.recorded_commands(dispatch) == 3);
        copy(middle, 0);
        copy(first, 1);

        ok(khaoz_gpu_commands_set_compute_pipeline(owner, commands, filled, nullptr));
        dispatch();
        copy(middle, 2);

        const auto fresh = device.buffer(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE);
        const auto fresh_set = set_for(owner, {output_layout, fresh});
        ok(khaoz_gpu_commands_set_compute_pipeline(owner, commands, gapped, nullptr));
        bind(1, fresh_set);
        dispatch();

        ok(khaoz_gpu_commands_set_compute_pipeline(owner, commands, filled, nullptr));
        bind(0, fresh_set);
        // The first actual write to the skipped buffer needs only a bind and dispatch.
        CHECK(control.recorded_commands(dispatch) == 2);
        copy(fresh, 3);
        ok(khaoz_gpu_commands_end(owner, commands, nullptr));
        ok(khaoz_gpu_submit(owner, commands, nullptr, 0, nullptr));
        uint32_t completed{};
        ok(khaoz_gpu_device_wait(owner, forever, &completed, nullptr));
        REQUIRE(completed == 1);

        void* mapped{};
        ok(khaoz_gpu_buffer_map(owner, readback, KHAOZ_GPU_MAP_READ, &mapped, nullptr));
        REQUIRE(mapped != nullptr);
        std::array<value, 4> seen{};
        std::memcpy(seen.data(), mapped, sizeof(seen));
        ok(khaoz_gpu_buffer_unmap(owner, readback, nullptr));
        const std::array expected{initial, shifted, shifted, shifted};
        CHECK(seen == expected);
        device.verify_and_close();
    }
}
