#include "skinned_upload.hpp"

#include "renderer_state.hpp"

#include <algorithm>
#include <stdexcept>
#include <utility>

namespace khaoz::render {
namespace {

constexpr std::size_t minimum_slots = 8;

} // namespace

void skin_slot_buffer::reserve(gfx::device gpu, std::size_t slots) {
    const auto held = live_ ? live_->slots : 0;
    if (slots <= held)
        return;
    const std::size_t limit = UINT32_MAX / slot_bytes_;
    if (slots > limit)
        throw std::length_error("The skin data exceeds the GPU buffer size limit");
    const auto grown = std::max({slots, minimum_slots, std::min(held * 2, limit)});
    pending_ = std::make_unique<storage>(
        gpu.create_buffer(static_cast<uint32_t>(grown) * slot_bytes_, gfx::buffer_usage::uniform), grown);
}

void skin_slot_buffer::publish() noexcept {
    if (pending_)
        live_ = std::move(pending_);
}

void skin_slot_buffer::abandon() noexcept {
    for (auto* item : {live_.get(), pending_.get()})
        if (item != nullptr)
            item->buffer.abandon();
}

pass_access skinned_upload::access(const pass_context& context) const {
    return {.active = !context.frame.images.skins.skins.empty()};
}

void skinned_upload::prepare(pass_context& context) {
    const auto& skins = context.frame.images.skins;
    const auto gpu = context.renderer.gpu;
    headers_.reserve(gpu, skins.headers.size());
    palettes_.reserve(gpu, skins.skins.size());
    // No bone index reaches past a skin's own bones, so the rest of its slot keeps what an earlier frame left.
    palette_image_.resize(skins.skins.size() * skin_palette_bytes);
    auto slot = std::span{palette_image_};
    for (const auto& skin : skins.skins) {
        const auto bones = std::as_bytes(std::span{skins.bones}.subspan(skin.first_bone, skin.bone_count));
        std::ranges::copy(bones, slot.begin());
        slot = slot.subspan(skin_palette_bytes);
    }
}

void skinned_upload::record(pass_context& context) {
    const auto& skins = context.frame.images.skins;
    upload(context.commands, headers_.buffer(), skins.headers);
    upload(context.commands, palettes_.buffer(), palette_image_);
    // Managed counts what a slot carries, and writes no header for a skin only a shadow map sees.
    context.result.skinned_upload_bytes = static_cast<uint32_t>(skins.bones.size() * sizeof(khaoz_render_bone_matrix)) +
                                          skins.drawn_count * static_cast<uint32_t>(sizeof(skin_header));
}

void skinned_upload::publish() noexcept {
    headers_.publish();
    palettes_.publish();
}

void skinned_upload::discard() noexcept {
    headers_.discard();
    palettes_.discard();
}

void skinned_upload::abandon() noexcept {
    headers_.abandon();
    palettes_.abandon();
}

} // namespace khaoz::render
