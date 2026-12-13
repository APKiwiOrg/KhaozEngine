#include "rigid_resources.hpp"

#include "environment_images.hpp"
#include "point_light_clusters.hpp"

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
    using enum rigid_binding_owner;
    const auto buffer = [&](rigid_binding_owner owner, uint32_t binding, uint32_t size, gfx::buffer_usage usage) {
        auto owned = gpu_.create_buffer(size, usage);
        const auto handle = owned.borrow();
        defaults_[binding] = resources_.add(std::move(owned));
        bindings_.publish(owner, binding, {handle.id(), 0, size});
        return handle;
    };
    const auto image = [&](rigid_binding_owner owner, uint32_t binding, const gfx::texture_desc& desc,
                           std::span<const std::byte> texels = {}) {
        auto owned = gpu_.create_texture(desc);
        const auto handle = owned.borrow();
        defaults_[binding] = resources_.add(std::move(owned));
        bindings_.publish(owner, binding, {handle.id()});
        if (!texels.empty())
            gpu_.upload_texture(handle, {desc.width, desc.height}, texels);
    };
    const auto sampler = [&](rigid_binding_owner owner, uint32_t binding, const gfx::sampler_desc& desc) {
        auto owned = gpu_.create_sampler(desc);
        bindings_.publish(owner, binding, {owned.borrow().id()});
        defaults_[binding] = resources_.add(std::move(owned));
    };

    auto default_linear = gpu_.create_sampler(wrapping(linear));
    for (const auto binding : {6u, 18u, 19u, 21u})
        bindings_.publish(material, binding, {default_linear.borrow().id()});
    linear_ = resources_.add(std::move(default_linear));
    point_ = resources_.add(gpu_.create_sampler(wrapping(point)));

    constexpr std::array<uint8_t, 4> white{255, 255, 255, 255};
    constexpr std::array<uint8_t, 4> normal{128, 128, 255, 255};
    constexpr std::array<uint8_t, 4> roughness{0, 0, 0, 255};
    constexpr std::array<uint8_t, 4> no_cut{};
    constexpr std::array<uint16_t, 4> no_caustics{0x3c00, 0x3c00, 0x3c00, 0x3c00};
    constexpr std::array<float, 1> no_shadow{1.0f};
    constexpr std::array<std::byte, sizeof(atmosphere_uniform)> no_atmosphere{};
    constexpr std::array<std::byte, 16> no_emissive{};
    constexpr uint32_t clusters = 16u * 9u * 24u;
    constexpr uint32_t water_volume_bytes = (clusters * 33u + 4096u * 12u + 4u) * sizeof(uint32_t);

    buffer(frame, 0, frame_uniform_bytes, gfx::buffer_usage::uniform);
    buffer(point_lights, 1, 16u * 48u, gfx::buffer_usage::structured_read);
    buffer(point_lights, 2, point_light_clusters::buffer_bytes, gfx::buffer_usage::structured_read);
    image(material, 3, {1, 1, rgba8_unorm, sampled}, std::as_bytes(std::span{white}));
    image(material, 4, {1, 1, rgba8_unorm, sampled}, std::as_bytes(std::span{normal}));
    image(material, 5, {1, 1, rgba8_unorm, sampled}, std::as_bytes(std::span{roughness}));
    // The shader returns before sampling until the directional pass publishes an atlas.
    image(cascade, 7, {1, 1, r32_float, render_target | sampled});
    sampler(cascade, 8, {point});
    image(point_shadows, 9, {1, 1, r32_float, sampled}, std::as_bytes(std::span{no_shadow}));
    image(point_shadows, 10, {1, 1, r32_float, sampled}, std::as_bytes(std::span{no_shadow}));
    const auto atmosphere_buffer =
        buffer(atmosphere, 11, static_cast<uint32_t>(no_atmosphere.size()), gfx::buffer_usage::uniform);
    gpu_.upload_buffer(atmosphere_buffer, 0, no_atmosphere);
    image(atmosphere, 12, rigid_atmosphere_resources::sky_view_desc);
    sampler(atmosphere, 13, {linear, wrap});
    image(interior_cut, 14, {1, 1, rgba8_unorm, sampled}, std::as_bytes(std::span{no_cut}));
    buffer(water, 15, water_volume_bytes, gfx::buffer_usage::structured_read);
    image(water, 16, {1, 1, rgba16_float, sampled}, std::as_bytes(std::span{no_caustics}));
    sampler(water, 17, {linear});
    image(material, 20, {1, 1, rgba8_unorm, sampled}, std::as_bytes(std::span{white}));
    const auto material_buffer =
        buffer(material, 22, static_cast<uint32_t>(no_emissive.size()), gfx::buffer_usage::uniform);
    gpu_.upload_buffer(material_buffer, 0, no_emissive);
}

gfx::layout_handle rigid_resources::layout() const { return resources_.borrow<resource_layout>(layout_); }

gfx::layout_handle rigid_resources::layout(const program_table& programs) {
    ensure_layout(programs);
    return layout();
}

gfx::buffer_handle rigid_resources::frame_uniform() const { return resources_.borrow<buffer>(defaults_[0]); }

gfx::sampler_handle rigid_resources::point_sampler() const { return resources_.borrow<sampler>(point_); }

gfx::buffer_handle rigid_resources::initial_point_lights() const {
    return resources_.borrow<gfx::object_kind::buffer>(defaults_[1]);
}

gfx::buffer_handle rigid_resources::point_clusters() const {
    return resources_.borrow<gfx::object_kind::buffer>(defaults_[2]);
}

gfx::sampler_handle rigid_resources::linear_sampler() const { return resources_.borrow<sampler>(linear_); }

rigid_atmosphere_resources rigid_resources::atmosphere() const {
    return {resources_.borrow<buffer>(defaults_[11]), resources_.borrow<texture>(defaults_[12]),
            resources_.borrow<sampler>(defaults_[13])};
}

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
        if (binding.kind != rigid_binding_owners.at(binding.binding).kind)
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
    return create_set(programs, albedo, sample, bindings_);
}

gfx::owned_handle<gfx::object_kind::resource_set> rigid_resources::create_set(const program_table& programs,
                                                                              gfx::texture_handle albedo,
                                                                              gfx::sampler_handle sample,
                                                                              const rigid_binding_table& bindings) {
    ensure_layout(programs);
    return gpu_.create_set(layout(), bindings.for_material(albedo, sample));
}

} // namespace khaoz::render
