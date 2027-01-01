#include "canvas_images.hpp"

#include "gpu/handles.hpp"
#include "gpu/texture_release.hpp"
#include "render/gfx/error.hpp"

#include <map>
#include <mutex>

namespace khaoz::render::canvas {
namespace {

constexpr auto stages = gfx::shader_stage::vertex | gfx::shader_stage::fragment;
constexpr std::array bindings{gfx::layout_element{gfx::resource_kind::sampled_texture, stages},
                              gfx::layout_element{gfx::resource_kind::sampler, stages},
                              gfx::layout_element{gfx::resource_kind::sampled_texture, stages},
                              gfx::layout_element{gfx::resource_kind::sampler, stages}};

} // namespace

struct images::cache final : gpu::texture_release_listener {
    std::mutex mutex;
    std::map<image_key, std::shared_ptr<picture_set>> entries;

    void texture_released(khaoz_gpu_handle texture) noexcept override {
        const std::lock_guard lock(mutex);
        std::erase_if(entries, [texture](const auto& entry) {
            return entry.first.texture == texture || entry.first.mask == texture;
        });
    }
};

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
    sets_ = std::make_shared<cache>();
    gpu::listen_for_texture_releases(device_.borrow().id(), sets_);
}

gpu::texture_sampling_extent images::extent(khaoz_gpu_handle picture) const noexcept {
    try {
        return {gpu::registry().inspect(device_.borrow().id(), picture, KHAOZ_GPU_KIND_TEXTURE).payload()};
    } catch (const gpu::refusal_error&) {
        return {};
    }
}

void images::require_live(const khaoz_canvas_picture& picture, uint32_t row) const {
    require_sampler(picture, row);
    try {
        static_cast<void>(gpu::registry().inspect(device_.borrow().id(), picture.texture, KHAOZ_GPU_KIND_TEXTURE));
    } catch (const gpu::refusal_error&) {
        throw input_failure{KHAOZ_CANVAS_REASON_TEXTURE, row};
    }
}

std::shared_ptr<const picture_set> images::prepare(image_key key, uint32_t source_row) {
    if (!key.texture)
        key.texture = white_.borrow().id();
    if (!key.mask)
        key.mask = white_.borrow().id();

    const std::lock_guard lock(sets_->mutex);
    auto& entries = sets_->entries;
    if (const auto found = entries.find(key); found != entries.end())
        return found->second;
    const auto& sampler = samplers_[2 * key.repeat + key.sampler];
    const std::array resources{gfx::resource_binding{key.texture}, gfx::resource_binding{sampler.borrow().id()},
                               gfx::resource_binding{key.mask},
                               gfx::resource_binding{samplers_[key.mask_sampler].borrow().id()}};
    try {
        return entries.emplace(key, std::make_shared<picture_set>(device_.create_set(layout_.borrow(), resources)))
            .first->second;
    } catch (const gfx::error& error) {
        if (error.refusal.reason == KHAOZ_GPU_REASON_SET_TEXTURE_USAGE)
            throw input_failure{KHAOZ_CANVAS_REASON_TEXTURE, source_row};
        throw;
    }
}

void images::release_sets_naming(gfx::texture_handle picture) { sets_->texture_released(picture.id()); }

void images::abandon() noexcept {
    layout_.abandon();
    white_.abandon();
    for (auto& sampler : samplers_)
        sampler.abandon();
    const std::lock_guard lock(sets_->mutex);
    for (auto& entry : sets_->entries)
        entry.second->abandon();
}

} // namespace khaoz::render::canvas
