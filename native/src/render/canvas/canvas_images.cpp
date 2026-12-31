#include "canvas_images.hpp"

#include "gpu/handles.hpp"
#include "render/gfx/error.hpp"

namespace khaoz::render::canvas {
namespace {

constexpr auto stages = gfx::shader_stage::vertex | gfx::shader_stage::fragment;
constexpr std::array bindings{gfx::layout_element{gfx::resource_kind::sampled_texture, stages},
                              gfx::layout_element{gfx::resource_kind::sampler, stages},
                              gfx::layout_element{gfx::resource_kind::sampled_texture, stages},
                              gfx::layout_element{gfx::resource_kind::sampler, stages}};

} // namespace

images::images(gfx::device device)
    : device_(device), layout_(device.create_layout(bindings)),
      white_(device.create_texture(
          {.width = 1, .height = 1, .format = gfx::pixel_format::rgba8_unorm, .usage = gfx::texture_usage::sampled})) {
    constexpr std::array pixel{std::byte{255}, std::byte{255}, std::byte{255}, std::byte{255}};
    device_.upload_texture(white_.borrow(), {1, 1}, pixel);
    for (size_t index = 0; index < samplers_.size(); ++index) {
        const auto mode = index >= 2 ? gfx::sampler_address::wrap : gfx::sampler_address::clamp;
        const auto filter = index % 2 == 0 ? gfx::sampler_filter::point : gfx::sampler_filter::linear;
        samplers_[index] = device.create_sampler({filter, mode, mode, mode});
    }
}

void images::require_live(const khaoz_canvas_picture& picture, uint32_t row) const {
    if (picture.sampler != KHAOZ_CANVAS_POINT && picture.sampler != KHAOZ_CANVAS_LINEAR)
        throw input_failure{KHAOZ_CANVAS_REASON_SAMPLER, row};
    try {
        static_cast<void>(gpu::registry().inspect(device_.borrow().id(), picture.texture, KHAOZ_GPU_KIND_TEXTURE));
    } catch (const gpu::refusal_error&) {
        throw input_failure{KHAOZ_CANVAS_REASON_TEXTURE, row};
    }
}

gfx::set_handle images::prepare(image_key key, uint32_t source_row) {
    if (!key.texture)
        key.texture = white_.borrow().id();
    if (!key.mask)
        key.mask = white_.borrow().id();

    if (const auto found = sets_.find(key); found != sets_.end())
        return found->second.borrow();
    std::erase_if(sets_, [&](const auto& entry) {
        const auto alive = [&](khaoz_gpu_handle token) {
            return gpu::registry().try_get<void>(device_.borrow().id(), token, KHAOZ_GPU_KIND_TEXTURE) != nullptr;
        };
        return !alive(entry.first.texture) || !alive(entry.first.mask);
    });
    const auto& sampler = samplers_[2 * key.repeat + key.sampler];
    const std::array resources{gfx::resource_binding{key.texture}, gfx::resource_binding{sampler.borrow().id()},
                               gfx::resource_binding{key.mask},
                               gfx::resource_binding{samplers_[key.mask_sampler].borrow().id()}};
    try {
        return sets_.emplace(key, device_.create_set(layout_.borrow(), resources)).first->second.borrow();
    } catch (const gfx::error& error) {
        if (error.refusal.reason == KHAOZ_GPU_REASON_SET_TEXTURE_USAGE)
            throw input_failure{KHAOZ_CANVAS_REASON_TEXTURE, source_row};
        throw;
    }
}

void images::release_sets_naming(gfx::texture_handle picture) {
    std::erase_if(sets_, [&](const auto& entry) {
        return entry.first.texture == picture.id() || entry.first.mask == picture.id();
    });
}

void images::abandon() noexcept {
    layout_.abandon();
    white_.abandon();
    for (auto& sampler : samplers_)
        sampler.abandon();
    for (auto& entry : sets_)
        entry.second.abandon();
}

} // namespace khaoz::render::canvas
