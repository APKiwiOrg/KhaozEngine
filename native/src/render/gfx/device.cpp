#include "device.hpp"
#include "gpu_call.hpp"

namespace khaoz::render::gfx {
namespace {

using detail::checked;
using detail::count;
using detail::create;
using detail::pack;
using detail::tokens;
using detail::value;

khaoz_gpu_shader_payload payload(const shader_code& code) {
    const std::span<const char> entry{code.entry_point};
    return {sizeof(khaoz_gpu_shader_payload),
            KHAOZ_GPU_DESCRIPTOR_VERSION,
            value(code.stage),
            value(code.kind),
            code.bytes.data(),
            entry.data(),
            count(code.bytes.size()),
            count(entry.size()),
            code.precise_math};
}

khaoz_gpu_shader_stage_desc spirv_payload(const shader_code& code) {
    const std::span<const char> entry{code.entry_point};
    return {sizeof(khaoz_gpu_shader_stage_desc),
            KHAOZ_GPU_DESCRIPTOR_VERSION,
            code.bytes.data(),
            entry.data(),
            count(code.bytes.size()),
            count(entry.size()),
            code.precise_math};
}

token create_spirv_program(device_handle device, const shader_code& vertex, const shader_code& fragment,
                           std::span<const shader_binding> bindings) {
    const auto vertex_wire = spirv_payload(vertex);
    const auto fragment_wire = spirv_payload(fragment);
    const auto reflected = pack(bindings, [](const shader_binding& binding) {
        return khaoz_gpu_shader_binding{sizeof(khaoz_gpu_shader_binding), KHAOZ_GPU_DESCRIPTOR_VERSION, binding.set,
                                        binding.binding, value(binding.kind)};
    });
    const khaoz_gpu_shader_program_desc wire{sizeof(wire),     KHAOZ_GPU_DESCRIPTOR_VERSION,
                                             &vertex_wire,     &fragment_wire,
                                             reflected.data(), count(reflected.size())};
    return create(operation::create_program, khaoz_gpu_shader_program_create, device, &wire);
}

auto pack_shader_bindings(std::span<const shader_binding> bindings) {
    return pack(bindings, [](const shader_binding& binding) {
        return khaoz_gpu_shader_binding_v2{sizeof(khaoz_gpu_shader_binding_v2),
                                           KHAOZ_GPU_DESCRIPTOR_VERSION,
                                           binding.set,
                                           binding.binding,
                                           value(binding.kind),
                                           value(binding.stages),
                                           binding.argument_index,
                                           value(binding.space)};
    });
}

auto destroy(device_handle device, token id) noexcept {
    return detail::call(operation::destroy_resource, khaoz_gpu_resource_destroy, device.id(), id);
}

} // namespace

// Checked retirement can refuse before the incoming token is taken.
// NOLINTNEXTLINE(bugprone-exception-escape,bugprone-unsafe-to-allow-exceptions)
resource_owner& resource_owner::operator=(resource_owner&& other) noexcept(false) {
    if (this != &other) {
        reset();
        device_ = other.device_;
        id_ = std::exchange(other.id_, 0);
    }
    return *this;
}

resource_owner::~resource_owner() noexcept {
    if (id_ != 0)
        static_cast<void>(destroy(device_, id_));
}

void resource_owner::reset() {
    if (id_ != 0) {
        destroy(device_, id_).check();
        id_ = 0;
    }
}

owned_handle<object_kind::buffer> device::create_buffer(uint32_t size_bytes, buffer_usage usage) const {
    const khaoz_gpu_buffer_desc wire{sizeof(wire), KHAOZ_GPU_DESCRIPTOR_VERSION, size_bytes, value(usage)};
    return {handle_, create(operation::create_buffer, khaoz_gpu_buffer_create, handle_, &wire)};
}

owned_handle<object_kind::texture> device::create_texture(const texture_desc& desc) const {
    const khaoz_gpu_texture_desc wire{
        sizeof(wire),      KHAOZ_GPU_DESCRIPTOR_VERSION, desc.width,        desc.height,       desc.mip_levels,
        desc.array_layers, value(desc.format),           value(desc.usage), desc.sample_count, desc.is_array};
    return {handle_, create(operation::create_texture, khaoz_gpu_texture_create, handle_, &wire)};
}

owned_handle<object_kind::sampler> device::create_sampler(const sampler_desc& desc) const {
    const khaoz_gpu_sampler_desc wire{
        sizeof(wire),          KHAOZ_GPU_DESCRIPTOR_VERSION, value(desc.filter),  value(desc.address_u),
        value(desc.address_v), value(desc.address_w),        desc.max_anisotropy, desc.mip_lod_bias};
    return {handle_, create(operation::create_sampler, khaoz_gpu_sampler_create, handle_, &wire)};
}

owned_handle<object_kind::program> device::create_program(const shader_code& vertex, const shader_code& fragment,
                                                          std::span<const shader_binding> bindings) const {
    // The SPIR-V graphics producer is exposed through the original program entry point.
    if (vertex.kind == payload_kind::spirv && fragment.kind == payload_kind::spirv &&
        vertex.stage == shader_stage::vertex && fragment.stage == shader_stage::fragment) {
        return {handle_, create_spirv_program(handle_, vertex, fragment, bindings)};
    }

    const auto vertex_wire = payload(vertex);
    const auto fragment_wire = payload(fragment);
    const auto reflected = pack_shader_bindings(bindings);
    const khaoz_gpu_graphics_program_desc wire{sizeof(wire),     KHAOZ_GPU_DESCRIPTOR_VERSION,
                                               &vertex_wire,     &fragment_wire,
                                               reflected.data(), count(reflected.size())};
    return {handle_, create(operation::create_program, khaoz_gpu_graphics_program_create, handle_, &wire)};
}

owned_handle<object_kind::compute_program>
device::create_compute_program(const shader_code& shader, std::span<const shader_binding> bindings,
                               const std::array<uint32_t, 3>& workgroup) const {
    const auto shader_wire = payload(shader);
    const auto reflected = pack_shader_bindings(bindings);
    const khaoz_gpu_compute_program_desc wire{sizeof(wire),
                                              KHAOZ_GPU_DESCRIPTOR_VERSION,
                                              &shader_wire,
                                              reflected.data(),
                                              count(reflected.size()),
                                              workgroup[0],
                                              workgroup[1],
                                              workgroup[2]};
    return {handle_, create(operation::create_program, khaoz_gpu_compute_program_create, handle_, &wire)};
}

owned_handle<object_kind::resource_layout> device::create_layout(std::span<const layout_element> elements) const {
    const auto packed = pack(elements, [](const layout_element& element) {
        return khaoz_gpu_resource_layout_element{sizeof(khaoz_gpu_resource_layout_element),
                                                 KHAOZ_GPU_DESCRIPTOR_VERSION, value(element.kind),
                                                 value(element.stages), element.dynamic_offset};
    });
    const khaoz_gpu_resource_layout_desc wire{sizeof(wire), KHAOZ_GPU_DESCRIPTOR_VERSION, packed.data(),
                                              count(packed.size())};
    return {handle_, create(operation::create_layout, khaoz_gpu_resource_layout_create, handle_, &wire)};
}

owned_handle<object_kind::resource_set> device::create_set(layout_handle layout,
                                                           std::span<const resource_binding> bindings) const {
    const auto packed = pack(bindings, [](const resource_binding& binding) {
        return khaoz_gpu_resource_binding{sizeof(khaoz_gpu_resource_binding), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                          binding.resource, binding.offset, binding.range_bytes};
    });
    const khaoz_gpu_resource_set_desc wire{sizeof(wire), KHAOZ_GPU_DESCRIPTOR_VERSION, layout.id(), packed.data(),
                                           count(packed.size())};
    return {handle_, create(operation::create_set, khaoz_gpu_resource_set_create, handle_, &wire)};
}

owned_handle<object_kind::pipeline> device::create_pipeline(const pipeline_desc& desc) const {
    const auto layouts = tokens(desc.layouts);
    const auto streams = pack(desc.streams, [](const vertex_stream& stream) {
        return khaoz_gpu_vertex_binding{sizeof(khaoz_gpu_vertex_binding), KHAOZ_GPU_DESCRIPTOR_VERSION, stream.stride,
                                        stream.instance_step};
    });
    const auto attributes = pack(desc.attributes, [](const vertex_attribute& attribute) {
        return khaoz_gpu_vertex_attribute{sizeof(khaoz_gpu_vertex_attribute), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                          attribute.stream, attribute.offset, value(attribute.format)};
    });
    const auto colors = pack(desc.colors, [](const color_attachment& target) {
        return khaoz_gpu_pipeline_attachment{sizeof(khaoz_gpu_pipeline_attachment),
                                             KHAOZ_GPU_DESCRIPTOR_VERSION,
                                             value(target.format),
                                             target.blend,
                                             value(target.source_color),
                                             value(target.destination_color),
                                             value(target.color_operation),
                                             value(target.source_alpha),
                                             value(target.destination_alpha),
                                             value(target.alpha_operation)};
    });
    const auto depth = desc.depth.value_or(depth_attachment{pixel_format::rgba8_unorm});
    const khaoz_gpu_graphics_pipeline_desc wire{.size = sizeof(wire),
                                                .version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                .program = desc.program.id(),
                                                .layouts = layouts.data(),
                                                .layout_count = count(layouts.size()),
                                                .vertex_bindings = streams.data(),
                                                .vertex_binding_count = count(streams.size()),
                                                .vertex_attributes = attributes.data(),
                                                .vertex_attribute_count = count(attributes.size()),
                                                .colors = colors.data(),
                                                .color_count = count(colors.size()),
                                                .has_depth = desc.depth.has_value(),
                                                .depth_format = value(depth.format),
                                                .sample_count = desc.sample_count,
                                                .topology = value(desc.primitives),
                                                .cull = value(desc.cull),
                                                .fill = value(desc.fill),
                                                .front_face = value(desc.winding),
                                                .depth_clip = desc.depth_clip,
                                                .depth_test = depth.test,
                                                .depth_write = depth.write,
                                                .depth_compare = value(depth.comparison),
                                                .blend_constant = {desc.blend_constant[0], desc.blend_constant[1],
                                                                   desc.blend_constant[2], desc.blend_constant[3]}};
    return {handle_, create(operation::create_pipeline, khaoz_gpu_graphics_pipeline_create, handle_, &wire)};
}

owned_handle<object_kind::compute_pipeline>
device::create_compute_pipeline(compute_program_handle program, std::span<const layout_handle> layouts) const {
    const auto sets = tokens(layouts);
    const khaoz_gpu_compute_pipeline_desc wire{sizeof(wire), KHAOZ_GPU_DESCRIPTOR_VERSION, program.id(), sets.data(),
                                               count(sets.size())};
    return {handle_, create(operation::create_pipeline, khaoz_gpu_compute_pipeline_create, handle_, &wire)};
}

owned_handle<object_kind::framebuffer> device::create_framebuffer(std::span<const texture_handle> colors,
                                                                  texture_handle depth) const {
    const auto images = tokens(colors);
    const khaoz_gpu_framebuffer_desc wire{sizeof(wire), KHAOZ_GPU_DESCRIPTOR_VERSION, images.data(),
                                          count(images.size()), depth.id()};
    return {handle_, create(operation::create_framebuffer, khaoz_gpu_framebuffer_create, handle_, &wire)};
}

owned_handle<object_kind::commands> device::create_commands() const {
    return {handle_, create(operation::create_commands, khaoz_gpu_commands_create, handle_)};
}

owned_handle<object_kind::fence> device::create_fence() const {
    return {handle_, create(operation::create_fence, khaoz_gpu_fence_create, handle_)};
}

void device::upload_buffer(buffer_handle buffer, uint32_t offset, std::span<const std::byte> data) const {
    checked(operation::upload_buffer, khaoz_gpu_buffer_update, handle_.id(), buffer.id(), offset, data.data(),
            count(data.size()));
}

void device::upload_texture(texture_handle texture, const texture_region& region,
                            std::span<const std::byte> data) const {
    const khaoz_gpu_texture_region wire{sizeof(wire),     KHAOZ_GPU_DESCRIPTOR_VERSION,
                                        region.mip_level, region.array_layer,
                                        region.x,         region.y,
                                        region.width,     region.height};
    checked(operation::upload_texture, khaoz_gpu_texture_update, handle_.id(), texture.id(), &wire, data.data(),
            count(data.size()));
}

void device::submit(command_handle commands, fence_handle fence) const {
    const auto id = fence.id();
    checked(operation::submit, khaoz_gpu_submit, handle_.id(), commands.id(), id != 0 ? &id : nullptr,
            id != 0 ? 1u : 0u);
}

bool device::fence_signaled(fence_handle fence) const {
    uint32_t signaled{};
    checked(operation::fence_signaled, khaoz_gpu_fence_signaled, handle_.id(), fence.id(), &signaled);
    return signaled != 0;
}

bool device::drain(uint64_t timeout_ns) const {
    uint32_t completed{};
    checked(operation::wait_device, khaoz_gpu_device_wait, handle_.id(), timeout_ns, &completed);
    return completed != 0;
}

void device::reset_fence(fence_handle fence) const {
    checked(operation::reset_fence, khaoz_gpu_fence_reset, handle_.id(), fence.id());
}

void device::frame_boundary() const {
    checked(operation::frame_boundary, khaoz_gpu_device_frame_boundary, handle_.id());
}

bool device::supports_sampler_anisotropy() const {
    khaoz_gpu_device_info_v3 info{};
    info.size = sizeof(info);
    info.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    checked(operation::describe_device, khaoz_gpu_device_describe_v3, handle_.id(), &info);
    return info.legacy.sampler_anisotropy != 0;
}

} // namespace khaoz::render::gfx
