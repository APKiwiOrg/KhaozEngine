#include "frame_targets.hpp"

#include <array>

namespace khaoz::render {

frame_targets::frame_targets(gfx::device gpu, frame_target_key key, uint64_t generation)
    : layout_(key), generation_(generation), images_(std::make_shared<viewport_images>()), passes_(gpu) {
    using enum frame_target;
    auto& attachments = images_->attachments;
    for (const auto kind : layout_.opaque_colors()) {
        const auto desc = layout_.describe(kind);
        attachments.at(index(kind)) = gpu.create_texture(desc);
        if (desc.sample_count > 1)
            images_->resolved.at(index(kind)) = gpu.create_texture(layout_.describe_resolved(kind));
    }
    const auto raster_depth = layout_.describe(depth);
    attachments.at(index(depth)) = gpu.create_texture(raster_depth);
    raster_sample_count_ = raster_depth.sample_count;
    for (const auto kind : {ping_a, ping_b})
        attachments.at(index(kind)) = gpu.create_texture(layout_.describe(kind));
}

gfx::texture_handle frame_targets::texture(frame_target kind) const {
    const auto resolved = images_->resolved.at(index(kind)).borrow();
    return resolved.id() != 0 ? resolved : attachment(kind);
}

std::vector<uint64_t> frame_targets::images() const {
    std::vector<uint64_t> ids;
    for (const auto* family : {&images_->attachments, &images_->resolved})
        for (const auto& image : *family)
            if (const auto id = image.borrow().id(); id != 0)
                ids.push_back(id);
    passes_.append_images(ids);
    return ids;
}

void frame_targets::abandon() noexcept {
    passes_.abandon();
    for (auto& image : images_->resolved)
        image.abandon();
    for (auto& image : images_->attachments)
        image.abandon();
}

frame_targets& frame_target_cache::ensure(gfx::device gpu, frame_target_key key) {
    // The bloom images are pass images with their own release, so switching them replaces no scene target.
    key.bloom = false;
    if (!active_ || active_->layout().key() != key) {
        const auto generation = active_ ? active_->generation() + 1 : 1;
        // GPU command recordings retain captured targets and sets through submission completion.
        active_ = frame_targets{gpu, key, generation};
    }
    return *active_;
}

void frame_target_cache::release_sets_naming(uint64_t resource) {
    if (active_)
        active_->passes().release_sets_naming(std::array{resource});
}

std::vector<uint64_t> frame_target_cache::replaced_by(const frame_targets& targets) const {
    if (!active_ || active_->generation() == targets.generation())
        return {};
    return active_->images();
}

void frame_target_cache::abandon() noexcept {
    if (active_)
        active_->abandon();
}

} // namespace khaoz::render
