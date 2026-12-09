#include "rigid_resources.hpp"

#include "asset_failure.hpp"

#include <algorithm>

namespace khaoz::render {
namespace {

using enum gfx::object_kind;
using enum gfx::pixel_format;
using enum gfx::sampler_address;
using enum gfx::sampler_filter;
using enum gfx::texture_usage;

constexpr gfx::sampler_desc wrapping(gfx::sampler_filter filter) { return {filter, wrap, wrap, wrap}; }

} // namespace

rigid_resources::rigid_resources(gfx::device gpu, resource_registry& resources) : gpu_(gpu), resources_(resources) {}

void rigid_resources::initialize() {
    const auto bind = [&](uint32_t binding, gfx::resource_kind kind, gfx::resource_binding resource) {
        bindings_[binding] = resource;
        binding_kinds_[binding] = kind;
    };
    const auto buffer = [&](uint32_t binding, uint32_t size, gfx::buffer_usage usage) {
        auto owned = gpu_.create_buffer(size, usage);
        const auto handle = owned.borrow();
        defaults_[binding] = resources_.add(std::move(owned));
        const auto kind = usage == gfx::buffer_usage::uniform ? gfx::resource_kind::uniform_buffer
                                                              : gfx::resource_kind::structured_read;
        bind(binding, kind, {handle.id(), 0, size});
        return handle;
    };
    const auto image = [&](uint32_t binding, const gfx::texture_desc& desc, std::span<const std::byte> texels = {}) {
        auto owned = gpu_.create_texture(desc);
        const auto handle = owned.borrow();
        defaults_[binding] = resources_.add(std::move(owned));
        bind(binding, gfx::resource_kind::sampled_texture, {handle.id()});
        if (!texels.empty())
            gpu_.upload_texture(handle, {desc.width, desc.height}, texels);
    };
    const auto sampler = [&](uint32_t binding, const gfx::sampler_desc& desc) {
        auto owned = gpu_.create_sampler(desc);
        bind(binding, gfx::resource_kind::sampler, {owned.borrow().id()});
        defaults_[binding] = resources_.add(std::move(owned));
    };

    auto default_linear = gpu_.create_sampler(wrapping(linear));
    for (const auto binding : {6u, 18u, 19u, 21u})
        bind(binding, gfx::resource_kind::sampler, {default_linear.borrow().id()});
    linear_ = resources_.add(std::move(default_linear));
    point_ = resources_.add(gpu_.create_sampler(wrapping(point)));

    constexpr std::array<uint8_t, 4> white{255, 255, 255, 255};
    constexpr std::array<uint8_t, 4> normal{128, 128, 255, 255};
    constexpr std::array<uint8_t, 4> roughness{0, 0, 0, 255};
    constexpr std::array<uint8_t, 4> no_cut{};
    constexpr std::array<uint16_t, 4> no_caustics{0x3c00, 0x3c00, 0x3c00, 0x3c00};
    constexpr std::array<float, 1> no_shadow{1.0f};
    constexpr std::array<std::byte, 384> no_atmosphere{};
    constexpr std::array<std::byte, 16> no_emissive{};
    constexpr uint32_t clusters = 16u * 9u * 24u;
    constexpr uint32_t light_cluster_bytes = clusters * 17u * 16u;
    constexpr uint32_t water_volume_bytes = (clusters * 33u + 4096u * 12u + 4u) * sizeof(uint32_t);

    buffer(0, frame_uniform_bytes, gfx::buffer_usage::uniform);
    buffer(1, 16u * 48u, gfx::buffer_usage::structured_read);
    buffer(2, light_cluster_bytes, gfx::buffer_usage::structured_read);
    image(3, {1, 1, rgba8_unorm, sampled}, std::as_bytes(std::span{white}));
    image(4, {1, 1, rgba8_unorm, sampled}, std::as_bytes(std::span{normal}));
    image(5, {1, 1, rgba8_unorm, sampled}, std::as_bytes(std::span{roughness}));
    // P2 replaces this atlas. The P1 shadow strength is zero, so the shader returns before sampling it.
    image(7, {1, 1, r32_float, render_target | sampled});
    sampler(8, {point});
    image(9, {1, 1, r32_float, sampled}, std::as_bytes(std::span{no_shadow}));
    image(10, {1, 1, r32_float, sampled}, std::as_bytes(std::span{no_shadow}));
    const auto atmosphere = buffer(11, static_cast<uint32_t>(no_atmosphere.size()), gfx::buffer_usage::uniform);
    gpu_.upload_buffer(atmosphere, 0, no_atmosphere);
    image(12, {192, 108, rgba16_float, render_target | sampled});
    sampler(13, {linear, wrap});
    image(14, {1, 1, rgba8_unorm, sampled}, std::as_bytes(std::span{no_cut}));
    buffer(15, water_volume_bytes, gfx::buffer_usage::structured_read);
    image(16, {1, 1, rgba16_float, sampled}, std::as_bytes(std::span{no_caustics}));
    sampler(17, {linear});
    image(20, {1, 1, rgba8_unorm, sampled}, std::as_bytes(std::span{white}));
    const auto material = buffer(22, static_cast<uint32_t>(no_emissive.size()), gfx::buffer_usage::uniform);
    gpu_.upload_buffer(material, 0, no_emissive);
}

gfx::layout_handle rigid_resources::layout() const { return resources_.borrow<resource_layout>(layout_); }

gfx::layout_handle rigid_resources::layout(const program_table& programs) {
    ensure_layout(programs);
    return layout();
}

gfx::buffer_handle rigid_resources::frame_uniform() const { return resources_.borrow<buffer>(defaults_[0]); }

gfx::sampler_handle rigid_resources::point_sampler() const { return resources_.borrow<sampler>(point_); }

gfx::sampler_handle rigid_resources::linear_sampler() const { return resources_.borrow<sampler>(linear_); }

gfx::texture_handle rigid_resources::placeholder(uint32_t binding) const {
    return binding < defaults_.size() ? resources_.borrow<texture>(defaults_[binding]) : gfx::texture_handle{};
}

void rigid_resources::ensure_layout(const program_table& programs) {
    if (layout_ != 0)
        return;
    const auto reflection = programs.graphics_bindings("model.rigid");
    if (!reflection)
        throw asset_failure{KHAOZ_ERROR_UNSUPPORTED, KHAOZ_ASSETS_REASON_PROGRAM_REQUIRED,
                            "Register the default model.rigid graphics program before creating materials"};

    std::vector<gfx::layout_element> elements(binding_count,
                                              {gfx::resource_kind::uniform_buffer, gfx::shader_stage::fragment});
    size_t count = 0;
    for (const auto& binding : *reflection) {
        if (binding.set != 0)
            continue;
        if (binding.binding >= binding_count)
            throw asset_failure{KHAOZ_ERROR_UNSUPPORTED, KHAOZ_ASSETS_REASON_PROGRAM_LAYOUT,
                                "The model.rigid set zero has a binding outside the P1 range"};
        if (binding.kind != binding_kinds_[binding.binding])
            throw asset_failure{KHAOZ_ERROR_UNSUPPORTED, KHAOZ_ASSETS_REASON_PROGRAM_LAYOUT,
                                "The model.rigid set zero has a binding incompatible with its P1 resource"};
        elements[binding.binding] = {binding.kind, binding.stages};
        ++count;
    }
    if (count != binding_count)
        throw asset_failure{KHAOZ_ERROR_UNSUPPORTED, KHAOZ_ASSETS_REASON_PROGRAM_LAYOUT,
                            "The model.rigid set zero has an incomplete binding table"};
    layout_ = resources_.add(gpu_.create_layout(elements));
    elements_ = std::move(elements);
}

gfx::owned_handle<gfx::object_kind::resource_set>
rigid_resources::create_set(const program_table& programs, gfx::texture_handle albedo, gfx::sampler_handle sample) {
    ensure_layout(programs);
    if (albedo.id() == 0)
        return gpu_.create_set(layout(), bindings_);
    auto bindings = bindings_;
    bindings[3] = {albedo.id()};
    bindings[6] = {sample.id()};
    return gpu_.create_set(layout(), bindings);
}

} // namespace khaoz::render
