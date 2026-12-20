#include "frame_targets.hpp"

#include <algorithm>
#include <stdexcept>

namespace khaoz::render {

frame_targets::frame_targets(gfx::device gpu, frame_target_key key, uint64_t generation)
    : gpu_(gpu), layout_(key), generation_(generation) {
    using enum frame_target;
    for (const auto kind : layout_.opaque_colors()) {
        const auto desc = layout_.describe(kind);
        images_.at(index(kind)) = gpu_.create_texture(desc);
        if (desc.sample_count > 1)
            resolved_.at(index(kind)) = gpu_.create_texture(layout_.describe_resolved(kind));
    }
    const auto raster_depth = layout_.describe(depth);
    images_.at(index(depth)) = gpu_.create_texture(raster_depth);
    raster_sample_count_ = raster_depth.sample_count;
    for (const auto kind : {ping_a, ping_b})
        images_.at(index(kind)) = gpu_.create_texture(layout_.describe(kind));
}

gfx::texture_handle frame_targets::texture(frame_target kind) const {
    const auto resolved = resolved_.at(index(kind)).borrow();
    return resolved.id() != 0 ? resolved : attachment(kind);
}

gfx::texture_handle frame_targets::texture(std::string_view name) const {
    const auto entry = pass_images_.find(name);
    if (entry == pass_images_.end())
        throw std::out_of_range("The pass has not prepared this target");
    return entry->second.texture.borrow();
}

gfx::texture_handle frame_targets::pass_texture(std::string_view name, const gfx::texture_desc& description) {
    const auto entry = pass_images_.find(name);
    if (entry != pass_images_.end()) {
        if (entry->second.description != description)
            throw std::logic_error("A pass target description must stay fixed within a viewport generation");
        return entry->second.texture.borrow();
    }
    return pass_images_.emplace(std::string{name}, named_image{description, gpu_.create_texture(description)})
        .first->second.texture.borrow();
}

void frame_targets::release_pass_texture(std::string_view name) {
    const auto entry = pass_images_.find(name);
    if (entry == pass_images_.end())
        return;
    const auto image = entry->second.texture.borrow().id();
    std::erase_if(sets_, [image](const auto& set) {
        return std::ranges::find(set.bindings, image, &gfx::resource_binding::resource) != set.bindings.end();
    });
    std::erase_if(framebuffers_, [image](const auto& framebuffer) {
        return framebuffer.depth.id() == image ||
               std::ranges::find(framebuffer.colors, image, &gfx::texture_handle::id) != framebuffer.colors.end();
    });
    pass_images_.erase(entry);
}

void frame_targets::release_resource_sets(std::string_view name) {
    std::erase_if(sets_, [name](const auto& set) { return set.name == name; });
}

gfx::framebuffer_handle frame_targets::framebuffer(std::span<const gfx::texture_handle> colors,
                                                   gfx::texture_handle depth) {
    const auto entry = std::ranges::find_if(framebuffers_, [&](const auto& candidate) {
        return candidate.depth.id() == depth.id() &&
               std::ranges::equal(candidate.colors, colors, {}, &gfx::texture_handle::id, &gfx::texture_handle::id);
    });
    if (entry != framebuffers_.end())
        return entry->framebuffer.borrow();
    return framebuffers_
        .emplace_back(framebuffer_entry{{colors.begin(), colors.end()}, depth, gpu_.create_framebuffer(colors, depth)})
        .framebuffer.borrow();
}

gfx::set_handle frame_targets::resource_set(std::string_view name, gfx::layout_handle layout,
                                            std::span<const gfx::resource_binding> bindings) {
    const auto entry = std::ranges::find_if(
        sets_, [&](const auto& candidate) { return candidate.name == name && candidate.layout.id() == layout.id(); });
    if (entry == sets_.end())
        return sets_
            .emplace_back(set_entry{
                std::string{name}, layout, {bindings.begin(), bindings.end()}, gpu_.create_set(layout, bindings)})
            .resource.borrow();
    if (!std::ranges::equal(entry->bindings, bindings)) {
        std::vector<gfx::resource_binding> replacement{bindings.begin(), bindings.end()};
        auto resource = gpu_.create_set(layout, bindings);
        entry->resource = std::move(resource);
        entry->bindings = std::move(replacement);
    }
    return entry->resource.borrow();
}

void frame_targets::abandon() noexcept {
    for (auto& entry : sets_)
        entry.resource.abandon();
    for (auto& entry : framebuffers_)
        entry.framebuffer.abandon();
    for (auto& [_, entry] : pass_images_)
        entry.texture.abandon();
    for (auto& image : resolved_)
        image.abandon();
    for (auto& image : images_)
        image.abandon();
}

frame_targets& frame_target_cache::ensure(gfx::device gpu, frame_target_key key) {
    if (!active_ || active_->layout().key() != key) {
        const auto generation = active_ ? active_->generation() + 1 : 1;
        // GPU command recordings retain captured targets and sets through submission completion.
        active_ = std::make_shared<frame_targets>(gpu, key, generation);
    }
    return *active_;
}

void frame_target_cache::abandon() noexcept {
    if (active_)
        active_->abandon();
}

} // namespace khaoz::render
