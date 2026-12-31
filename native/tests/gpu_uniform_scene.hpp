#pragma once

#include "gpu_records.hpp"
#include "gpu_test_device.hpp"

#include <array>
#include <cstring>
#include <functional>
#include <span>
#include <string_view>

namespace khaoz::gpu::test {

using uniform_color = std::array<float, 4>;
inline constexpr uniform_color red{1, 0, 0, 1};
inline constexpr uniform_color green{0, 1, 0, 1};
inline constexpr uniform_color blue{0, 0, 1, 1};
inline constexpr uniform_color white{1, 1, 1, 1};
inline constexpr uniform_color black{0, 0, 0, 1};

struct uniform_shader {
    std::span<const std::byte> bytes;
    std::string_view entry;
};

struct uniform_shaders {
    khaoz_gpu_shader_payload_kind kind;
    uniform_shader vertex;
    uniform_shader fragment;
    uniform_shader compute;
};

// Paints one uniform slot per column, so the picture shows the bytes each draw read.
class uniform_scene {
  public:
    static constexpr uint32_t columns = 4;
    static constexpr uint32_t slot_bytes = 256;
    using picture = std::array<uniform_color, columns>;

    uniform_scene(khaoz_gpu_handle device, const uniform_shaders& shaders) : owner(device) {
        uniform = buffer({.usage = KHAOZ_GPU_BUFFER_UNIFORM});
        storage_ = buffer({.usage = KHAOZ_GPU_BUFFER_STRUCTURED_WRITE});
        staging_ = buffer({.usage = KHAOZ_GPU_BUFFER_STAGING});
        color_ = image(KHAOZ_GPU_TEXTURE_RENDER_TARGET);
        readable_ = image(KHAOZ_GPU_TEXTURE_STAGING);
        auto target = record<khaoz_gpu_framebuffer_desc>();
        target.colors = &color_;
        target.color_count = 1;
        ok(khaoz_gpu_framebuffer_create(owner, &target, &framebuffer_, nullptr));
        create_draws(shaders);
        create_copies(shaders);
    }

    khaoz_gpu_handle list() const {
        khaoz_gpu_handle id{};
        ok(khaoz_gpu_commands_create(owner, &id, nullptr));
        return id;
    }

    void bind_target(khaoz_gpu_handle list) const {
        ok(khaoz_gpu_commands_set_framebuffer(owner, list, framebuffer_, nullptr, nullptr));
    }

    khaoz_gpu_handle begin() const {
        const auto id = list();
        ok(khaoz_gpu_commands_begin(owner, id, nullptr));
        bind_target(id);
        ok(khaoz_gpu_commands_set_pipeline(owner, id, draws_, nullptr));
        return id;
    }

    void clear(khaoz_gpu_handle list) const {
        auto value = record<khaoz_gpu_color_clear_desc>();
        value.alpha = 1;
        ok(khaoz_gpu_commands_clear_color(owner, list, &value, nullptr));
    }

    void write(khaoz_gpu_handle list, uint32_t offset, std::span<const std::byte> bytes) const {
        ok(khaoz_gpu_commands_update_buffer(owner, list, uniform, offset, bytes.data(),
                                            static_cast<uint32_t>(bytes.size()), nullptr));
    }

    void write(khaoz_gpu_handle list, uint32_t slot, const uniform_color& value) const {
        write(list, slot * slot_bytes, std::as_bytes(std::span(value)));
    }

    void write_now(uint32_t slot, const uniform_color& value) const {
        ok(khaoz_gpu_buffer_update(owner, uniform, slot * slot_bytes, value.data(), sizeof(value), nullptr));
    }

    void draw(khaoz_gpu_handle list, uint32_t column, uint32_t slot) const {
        draw(list, {.column = column, .set = dynamic_, .offset = slot * slot_bytes});
    }

    // Selects the slot with the set instead of a dynamic offset.
    void draw_fixed(khaoz_gpu_handle list, uint32_t column, uint32_t slot) const {
        ok(khaoz_gpu_commands_set_pipeline(owner, list, fixed_draws_, nullptr));
        draw(list, {.column = column, .set = fixed_.at(slot), .offset = 0});
    }

    void dispatch(khaoz_gpu_handle list, uint32_t column, uint32_t slot) const {
        ok(khaoz_gpu_commands_set_compute_pipeline(owner, list, copies_, nullptr));
        ok(khaoz_gpu_commands_set_compute_resource_set(owner, list, copied_.at(column), 0, slot * slot_bytes, nullptr));
        auto group = record<khaoz_gpu_dispatch_desc>();
        group.group_count_x = group.group_count_y = group.group_count_z = 1;
        ok(khaoz_gpu_commands_dispatch(owner, list, &group, nullptr));
        copy(list, storage_, column * slot_bytes, column);
    }

    void copy(khaoz_gpu_handle list, uint32_t column, uint32_t slot) const {
        copy(list, uniform, slot * slot_bytes, column);
    }

    // Writes the slot with a buffer copy.
    void fill(khaoz_gpu_handle list, uint32_t slot, const uniform_color& value) const {
        const auto source = buffer({.usage = KHAOZ_GPU_BUFFER_VERTEX});
        ok(khaoz_gpu_buffer_update(owner, source, 0, value.data(), sizeof(value), nullptr));
        ok(khaoz_gpu_commands_copy_buffer(owner, list, source, 0, uniform, slot * slot_bytes, sizeof(value), nullptr));
    }

    void submit(khaoz_gpu_handle list) const {
        ok(khaoz_gpu_commands_end(owner, list, nullptr));
        ok(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr));
    }

    picture painted() const {
        const auto readback = list();
        ok(khaoz_gpu_commands_begin(owner, readback, nullptr));
        ok(khaoz_gpu_commands_copy_texture(owner, readback, color_, readable_, nullptr, nullptr));
        submit(readback);
        wait();
        khaoz_gpu_texture_mapping mapped{};
        ok(khaoz_gpu_texture_try_map(owner, readable_, 0, KHAOZ_GPU_MAP_READ, &mapped, nullptr));
        REQUIRE(mapped.data != nullptr);
        picture result{};
        const std::span texels(static_cast<const uint8_t*>(mapped.data), columns * size_t{4});
        for (size_t index = 0; index < texels.size(); ++index)
            result.at(index / 4).at(index % 4) = static_cast<float>(texels[index]) / 255.f;
        ok(khaoz_gpu_texture_unmap(owner, readable_, nullptr));
        return result;
    }

    // What the copies and dispatches read, by column.
    picture copied() const {
        wait();
        void* mapped{};
        ok(khaoz_gpu_buffer_map(owner, staging_, KHAOZ_GPU_MAP_READ, &mapped, nullptr));
        REQUIRE(mapped != nullptr);
        picture result{};
        const std::span bytes(static_cast<const std::byte*>(mapped), columns * size_t{slot_bytes});
        for (size_t column = 0; column < columns; ++column)
            std::memcpy(result.at(column).data(), bytes.subspan(column * slot_bytes).data(), sizeof(uniform_color));
        ok(khaoz_gpu_buffer_unmap(owner, staging_, nullptr));
        return result;
    }

    void wait() const {
        uint32_t complete{};
        ok(khaoz_gpu_device_wait(owner, forever, &complete, nullptr));
        REQUIRE(complete == 1);
    }

    struct buffer_request {
        uint32_t usage;
        uint32_t bytes = columns * slot_bytes;
    };

    khaoz_gpu_handle buffer(buffer_request request) const {
        auto desc = record<khaoz_gpu_buffer_desc>();
        desc.size_bytes = request.bytes;
        desc.usage = request.usage;
        khaoz_gpu_handle id{};
        ok(khaoz_gpu_buffer_create(owner, &desc, &id, nullptr));
        return id;
    }

    const khaoz_gpu_handle owner;
    khaoz_gpu_handle uniform{};

  private:
    struct cell {
        uint32_t column;
        khaoz_gpu_handle set;
        uint32_t offset;
    };

    void draw(khaoz_gpu_handle list, const cell& painted) const {
        auto area = record<khaoz_gpu_scissor_desc>();
        area.x = painted.column;
        area.width = area.height = 1;
        ok(khaoz_gpu_commands_set_scissor(owner, list, &area, nullptr));
        ok(khaoz_gpu_commands_set_graphics_resource_set(owner, list, painted.set, 0, painted.offset, nullptr));
        auto triangle = record<khaoz_gpu_draw_desc>();
        triangle.vertex_count = 3;
        triangle.instance_count = 1;
        ok(khaoz_gpu_commands_draw(owner, list, &triangle, nullptr));
    }

    void copy(khaoz_gpu_handle list, khaoz_gpu_handle source, uint32_t offset, uint32_t column) const {
        ok(khaoz_gpu_commands_copy_buffer(owner, list, source, offset, staging_, column * slot_bytes,
                                          sizeof(uniform_color), nullptr));
    }

    khaoz_gpu_handle image(uint32_t usage) const {
        auto desc = record<khaoz_gpu_texture_desc>();
        desc.width = columns;
        desc.height = desc.mip_levels = desc.array_layers = desc.sample_count = 1;
        desc.format = KHAOZ_GPU_FORMAT_RGBA8_UNORM;
        desc.usage = usage;
        khaoz_gpu_handle id{};
        ok(khaoz_gpu_texture_create(owner, &desc, &id, nullptr));
        return id;
    }

    static khaoz_gpu_shader_payload payload(khaoz_gpu_shader_payload_kind kind, const uniform_shader& shader,
                                            uint32_t stage) {
        auto result = record<khaoz_gpu_shader_payload>();
        result.stage = stage;
        result.kind = kind;
        result.bytes = shader.bytes.data();
        result.byte_count = static_cast<uint32_t>(shader.bytes.size());
        result.entry_point = shader.entry.data();
        result.entry_point_bytes = static_cast<uint32_t>(shader.entry.size());
        return result;
    }

    static std::array<khaoz_gpu_shader_binding_v2, 2> reflected(uint32_t stage) {
        std::array rows{record<khaoz_gpu_shader_binding_v2>(), record<khaoz_gpu_shader_binding_v2>()};
        for (uint32_t binding = 0; binding < rows.size(); ++binding) {
            rows.at(binding).binding = rows.at(binding).metal_index = binding;
            rows.at(binding).stages = stage;
            rows.at(binding).metal_namespace = KHAOZ_GPU_METAL_NAMESPACE_BUFFER;
        }
        rows[0].kind = KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER;
        rows[1].kind = KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_WRITE;
        return rows;
    }

    struct layout_shape {
        uint32_t stage;
        uint32_t count;
        uint32_t dynamic;
    };

    khaoz_gpu_handle layout(layout_shape shape) const {
        std::array elements{record<khaoz_gpu_resource_layout_element>(), record<khaoz_gpu_resource_layout_element>()};
        elements[0].kind = KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER;
        elements[0].dynamic_offset = shape.dynamic;
        elements[1].kind = KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_WRITE;
        elements[0].stages = elements[1].stages = shape.stage;
        auto desc = record<khaoz_gpu_resource_layout_desc>();
        desc.elements = elements.data();
        desc.element_count = shape.count;
        khaoz_gpu_handle id{};
        ok(khaoz_gpu_resource_layout_create(owner, &desc, &id, nullptr));
        return id;
    }

    struct set_shape {
        uint32_t count;
        uint32_t uniform_slot;
        uint32_t storage_slot;
    };

    khaoz_gpu_handle set(khaoz_gpu_handle layout, set_shape shape) const {
        std::array bindings{record<khaoz_gpu_resource_binding>(), record<khaoz_gpu_resource_binding>()};
        bindings[0].resource = uniform;
        bindings[1].resource = storage_;
        bindings[0].offset = shape.uniform_slot * slot_bytes;
        bindings[1].offset = shape.storage_slot * slot_bytes;
        bindings[0].range_bytes = bindings[1].range_bytes = sizeof(uniform_color);
        auto desc = record<khaoz_gpu_resource_set_desc>();
        desc.layout = layout;
        desc.bindings = bindings.data();
        desc.binding_count = shape.count;
        khaoz_gpu_handle id{};
        ok(khaoz_gpu_resource_set_create(owner, &desc, &id, nullptr));
        return id;
    }

    static khaoz_gpu_shader_stage_desc spirv_stage(const uniform_shader& shader) {
        auto result = record<khaoz_gpu_shader_stage_desc>();
        result.spirv = shader.bytes.data();
        result.spirv_bytes = static_cast<uint32_t>(shader.bytes.size());
        result.entry_point = shader.entry.data();
        result.entry_point_bytes = static_cast<uint32_t>(shader.entry.size());
        return result;
    }

    // Vulkan takes its graphics stages through the untyped call only.
    khaoz_gpu_handle spirv_program(const uniform_shaders& shaders) const {
        const auto vertex = spirv_stage(shaders.vertex);
        const auto fragment = spirv_stage(shaders.fragment);
        auto binding = record<khaoz_gpu_shader_binding>();
        binding.kind = KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER;
        auto desc = record<khaoz_gpu_shader_program_desc>();
        desc.vertex = &vertex;
        desc.fragment = &fragment;
        desc.bindings = &binding;
        desc.binding_count = 1;
        khaoz_gpu_handle id{};
        ok(khaoz_gpu_shader_program_create(owner, &desc, &id, nullptr));
        return id;
    }

    khaoz_gpu_handle msl_program(const uniform_shaders& shaders) const {
        const auto vertex = payload(shaders.kind, shaders.vertex, KHAOZ_GPU_SHADER_VERTEX);
        const auto fragment = payload(shaders.kind, shaders.fragment, KHAOZ_GPU_SHADER_FRAGMENT);
        const auto rows = reflected(KHAOZ_GPU_SHADER_FRAGMENT);
        auto desc = record<khaoz_gpu_graphics_program_desc>();
        desc.vertex = &vertex;
        desc.fragment = &fragment;
        desc.bindings = rows.data();
        desc.binding_count = 1;
        khaoz_gpu_handle id{};
        ok(khaoz_gpu_graphics_program_create(owner, &desc, &id, nullptr));
        return id;
    }

    void create_draws(const uniform_shaders& shaders) {
        auto color = record<khaoz_gpu_pipeline_attachment>();
        color.format = KHAOZ_GPU_FORMAT_RGBA8_UNORM;
        const std::array layouts{layout({.stage = KHAOZ_GPU_SHADER_FRAGMENT, .count = 1, .dynamic = 1}),
                                 layout({.stage = KHAOZ_GPU_SHADER_FRAGMENT, .count = 1, .dynamic = 0})};
        auto desc = record<khaoz_gpu_graphics_pipeline_desc>();
        desc.program = shaders.kind == KHAOZ_GPU_SHADER_PAYLOAD_SPIRV ? spirv_program(shaders) : msl_program(shaders);
        desc.colors = &color;
        desc.layout_count = desc.color_count = desc.sample_count = desc.depth_clip = 1;
        desc.cull = KHAOZ_GPU_CULL_NONE;
        desc.layouts = &layouts[0];
        ok(khaoz_gpu_graphics_pipeline_create(owner, &desc, &draws_, nullptr));
        desc.layouts = &layouts[1];
        ok(khaoz_gpu_graphics_pipeline_create(owner, &desc, &fixed_draws_, nullptr));
        dynamic_ = set(layouts[0], {.count = 1, .uniform_slot = 0, .storage_slot = 0});
        for (uint32_t slot = 0; slot < columns; ++slot)
            fixed_.at(slot) = set(layouts[1], {.count = 1, .uniform_slot = slot, .storage_slot = 0});
    }

    void create_copies(const uniform_shaders& shaders) {
        const auto compute = payload(shaders.kind, shaders.compute, KHAOZ_GPU_SHADER_COMPUTE);
        const auto rows = reflected(KHAOZ_GPU_SHADER_COMPUTE);
        auto stage = record<khaoz_gpu_compute_program_desc>();
        stage.shader = &compute;
        stage.bindings = rows.data();
        stage.binding_count = static_cast<uint32_t>(rows.size());
        stage.workgroup_x = stage.workgroup_y = stage.workgroup_z = 1;
        const auto sets = layout({.stage = KHAOZ_GPU_SHADER_COMPUTE, .count = 2, .dynamic = 1});
        auto desc = record<khaoz_gpu_compute_pipeline_desc>();
        ok(khaoz_gpu_compute_program_create(owner, &stage, &desc.program, nullptr));
        desc.layouts = &sets;
        desc.layout_count = 1;
        ok(khaoz_gpu_compute_pipeline_create(owner, &desc, &copies_, nullptr));
        for (uint32_t column = 0; column < columns; ++column)
            copied_.at(column) = set(sets, {.count = 2, .uniform_slot = 0, .storage_slot = column});
    }

    khaoz_gpu_handle storage_{};
    khaoz_gpu_handle staging_{};
    khaoz_gpu_handle color_{};
    khaoz_gpu_handle readable_{};
    khaoz_gpu_handle framebuffer_{};
    khaoz_gpu_handle draws_{};
    khaoz_gpu_handle fixed_draws_{};
    khaoz_gpu_handle dynamic_{};
    std::array<khaoz_gpu_handle, columns> fixed_{};
    khaoz_gpu_handle copies_{};
    std::array<khaoz_gpu_handle, columns> copied_{};
};

// Reads how many render passes a recording really opened.
using pass_reader = std::function<uint32_t(khaoz_gpu_handle)>;

void check_writes_ahead_of_their_draws(const uniform_scene& scene, const pass_reader& passes);
void check_writes_behind_a_use(const uniform_scene& scene);
void check_overlapping_writes(const uniform_scene& scene);
void check_device_writes_around_a_list(const uniform_scene& scene);
void check_dropped_list(const uniform_scene& scene);
void check_lists_recorded_together(const uniform_scene& scene);

} // namespace khaoz::gpu::test
