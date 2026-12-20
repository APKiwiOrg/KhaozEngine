#include "frame_targets.hpp"

#include <algorithm>
#include <stdexcept>
#include <utility>

namespace khaoz::render {
namespace {

constexpr auto image_name = [](const auto& image) -> std::string_view { return image->name; };

} // namespace

frame_targets::frame_targets(gfx::device gpu, frame_target_key key, uint64_t generation)
    : gpu_(gpu), layout_(key), generation_(generation), images_(std::make_shared<viewport_images>()) {
    using enum frame_target;
    auto& attachments = images_->attachments;
    for (const auto kind : layout_.opaque_colors()) {
        const auto desc = layout_.describe(kind);
        attachments.at(index(kind)) = gpu_.create_texture(desc);
        if (desc.sample_count > 1)
            images_->resolved.at(index(kind)) = gpu_.create_texture(layout_.describe_resolved(kind));
    }
    const auto raster_depth = layout_.describe(depth);
    attachments.at(index(depth)) = gpu_.create_texture(raster_depth);
    raster_sample_count_ = raster_depth.sample_count;
    for (const auto kind : {ping_a, ping_b})
        attachments.at(index(kind)) = gpu_.create_texture(layout_.describe(kind));
}

gfx::texture_handle frame_targets::texture(frame_target kind) const {
    const auto resolved = images_->resolved.at(index(kind)).borrow();
    return resolved.id() != 0 ? resolved : attachment(kind);
}

gfx::texture_handle frame_targets::texture(std::string_view name) const {
    const auto entry = std::ranges::find(pass_images_, name, image_name);
    if (entry == pass_images_.end())
        throw std::out_of_range("The pass has not prepared this target");
    return (*entry)->texture.borrow();
}

gfx::texture_handle frame_targets::pass_texture(std::string_view name, const gfx::texture_desc& description) {
    const auto entry = std::ranges::find(pass_images_, name, image_name);
    if (entry != pass_images_.end() && (*entry)->description == description)
        return (*entry)->texture.borrow();
    auto created =
        std::make_shared<named_image>(named_image{std::string{name}, description, gpu_.create_texture(description)});
    release_pass_texture(name);
    return pass_images_.emplace_back(std::move(created))->texture.borrow();
}

void frame_targets::release_pass_texture(std::string_view name) {
    const auto entry = std::ranges::find(pass_images_, name, image_name);
    if (entry == pass_images_.end())
        return;
    const auto image = (*entry)->texture.borrow().id();
    std::erase_if(sets_, [image](const auto& set) {
        return std::ranges::find(set->bindings, image, &gfx::resource_binding::resource) != set->bindings.end();
    });
    std::erase_if(framebuffers_, [image](const auto& framebuffer) {
        return framebuffer->depth.id() == image ||
               std::ranges::find(framebuffer->colors, image, &gfx::texture_handle::id) != framebuffer->colors.end();
    });
    pass_images_.erase(entry);
}

void frame_targets::release_resource_sets(std::string_view name) {
    std::erase_if(sets_, [name](const auto& set) { return set->name == name; });
}

gfx::framebuffer_handle frame_targets::framebuffer(std::span<const gfx::texture_handle> colors,
                                                   gfx::texture_handle depth) {
    const auto entry = std::ranges::find_if(framebuffers_, [&](const auto& candidate) {
        return candidate->depth.id() == depth.id() &&
               std::ranges::equal(candidate->colors, colors, {}, &gfx::texture_handle::id, &gfx::texture_handle::id);
    });
    if (entry != framebuffers_.end())
        return (*entry)->framebuffer.borrow();
    auto created = std::make_shared<framebuffer_entry>(
        framebuffer_entry{{colors.begin(), colors.end()}, depth, gpu_.create_framebuffer(colors, depth)});
    return framebuffers_.emplace_back(std::move(created))->framebuffer.borrow();
}

gfx::set_handle frame_targets::resource_set(std::string_view name, gfx::layout_handle layout,
                                            std::span<const gfx::resource_binding> bindings) {
    const auto entry = std::ranges::find_if(
        sets_, [&](const auto& candidate) { return candidate->name == name && candidate->layout.id() == layout.id(); });
    if (entry != sets_.end() && std::ranges::equal((*entry)->bindings, bindings))
        return (*entry)->resource.borrow();
    // An entry another copy still holds is replaced here and never changed in place.
    auto created = std::make_shared<set_entry>(
        set_entry{std::string{name}, layout, {bindings.begin(), bindings.end()}, gpu_.create_set(layout, bindings)});
    if (entry == sets_.end())
        return sets_.emplace_back(std::move(created))->resource.borrow();
    *entry = std::move(created);
    return (*entry)->resource.borrow();
}

void frame_targets::abandon() noexcept {
    for (const auto& entry : sets_)
        entry->resource.abandon();
    for (const auto& entry : framebuffers_)
        entry->framebuffer.abandon();
    for (const auto& entry : pass_images_)
        entry->texture.abandon();
    for (auto& image : images_->resolved)
        image.abandon();
    for (auto& image : images_->attachments)
        image.abandon();
}

frame_targets& frame_target_cache::ensure(gfx::device gpu, frame_target_key key) {
    if (!active_ || active_->layout().key() != key) {
        const auto generation = active_ ? active_->generation() + 1 : 1;
        // GPU command recordings retain captured targets and sets through submission completion.
        active_ = frame_targets{gpu, key, generation};
    }
    return *active_;
}

void frame_target_cache::abandon() noexcept {
    if (active_)
        active_->abandon();
}

} // namespace khaoz::render
