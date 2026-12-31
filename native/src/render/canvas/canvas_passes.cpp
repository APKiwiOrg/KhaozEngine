#include "canvas_passes.hpp"

#include <algorithm>
#include <tuple>

namespace khaoz::render::canvas {
namespace {

auto picture_of(image_key& key) { return std::tie(key.texture, key.sampler, key.repeat, key.layer); }
auto picture_of(const image_key& key) { return std::tie(key.texture, key.sampler, key.repeat, key.layer); }
auto mask_of(image_key& key) { return std::tie(key.mask, key.mask_sampler, key.letters); }
auto mask_of(const image_key& key) { return std::tie(key.mask, key.mask_sampler, key.letters); }

bool plain_row(const instance& item) noexcept {
    if (item.scope_meta[0] != 0 || !axis_aligned(item.inverse))
        return false;
    if (item.meta[0] == layer_composite)
        return item.meta[3] == 0;
    if (item.radii != vector{})
        return false;
    constexpr uint32_t picture_effects = KHAOZ_CANVAS_PICTURE_PAINT | KHAOZ_CANVAS_PICTURE_PREMULTIPLIED;
    return (item.meta[0] == KHAOZ_CANVAS_PICTURE && (item.meta[1] & picture_effects) == 0) ||
           item.meta[0] == KHAOZ_CANVAS_TEXT ||
           (item.meta[0] == KHAOZ_CANVAS_BOX && item.parameters[0] == 0 && item.meta[2] == 0 &&
            (item.meta[1] & KHAOZ_CANVAS_BOX_MIX) == 0);
}

} // namespace

bool image_key::join(const image_key& next) noexcept {
    if (pictured() && next.pictured() && picture_of(*this) != picture_of(next))
        return false;
    if (masked() && next.masked() && mask_of(*this) != mask_of(next))
        return false;
    if (next.pictured())
        picture_of(*this) = picture_of(next);
    if (next.masked())
        mask_of(*this) = mask_of(next);
    return true;
}

void passes::begin(layer_size host) {
    pending_.clear();
    passes_.clear();
    execution_.clear();
    instances_.clear();
    runs_.clear();
    quads_.clear();
    static_cast<void>(add(host));
}

uint32_t passes::add(layer_size size) {
    const auto index = static_cast<uint32_t>(passes_.size());
    passes_.push_back(pass{.size = size});
    return index;
}

void passes::close(uint32_t index) {
    if (!passes_[index].empty())
        execution_.push_back(index);
}

void passes::append(uint32_t target, const instance& item, image_key key, uint32_t source_row) {
    const auto index = static_cast<uint32_t>(pending_.size());
    auto& output = passes_[target];
    if (output.empty())
        output.first_draw = index;
    else
        pending_[output.last_draw].next = index;
    output.last_draw = index;
    pending_.push_back({item, key, source_row});
}

void passes::batch(const draw& item, uint32_t first_run, quad_mode mode, canvas_quads::tables lookups) {
    const auto first = static_cast<uint32_t>(instances_.size());
    const bool pictured = runs_.size() > first_run && runs_.back().image.pictured();
    if (runs_.size() == first_run || !runs_.back().image.join(item.image))
        runs_.push_back({item.image, first, 0, item.row, static_cast<uint32_t>(quads_.pieces().size()), 0});
    else if (!pictured && item.image.pictured())
        runs_.back().first_image_row = item.row;
    ++runs_.back().count;
    instances_.push_back(item.item);
    instances_.back().scope_meta[1] = plain_row(item.item);
    quads_.append(instances_.back(), {.row = first, .sampler = item.image.sampler}, mode, lookups);
    runs_.back().quad_count = static_cast<uint32_t>(quads_.pieces().size()) - runs_.back().first_quad;
}

void passes::finish(quad_mode mode, canvas_quads::tables lookups) {
    if (passes_[0].empty()) {
        execution_.clear();
        return;
    }
    close(0);
    instances_.reserve(pending_.size());
    quads_.reserve(pending_.size());
    for (const auto index : execution_) {
        auto& output = passes_[index];
        output.first_run = static_cast<uint32_t>(runs_.size());
        for (uint32_t slot = output.first_draw; slot != KHAOZ_CANVAS_NO_ROW; slot = pending_[slot].next)
            batch(pending_[slot], output.first_run, mode, lookups);
        output.end_run = static_cast<uint32_t>(runs_.size());
        for (auto& batch : std::span{runs_}.subspan(output.first_run)) {
            const auto pieces = quads_.pieces().subspan(batch.first_quad, batch.quad_count);
            batch.short_path = true;
            batch.compact_path = true;
            for (const auto& piece : pieces) {
                if (piece.kind == quad_kind::exact) {
                    batch.short_path = false;
                    batch.compact_path = false;
                    break;
                }
                if (!batch.compact_path || piece.kind == quad_kind::copy || piece.kind == quad_kind::copy_tint ||
                    piece.kind == quad_kind::color)
                    continue;
                const auto& item = instances_[piece.row];
                batch.compact_path = piece.kind == quad_kind::plain && item.geometry == piece.bounds &&
                                     (item.meta[0] == KHAOZ_CANVAS_BOX || item.meta[0] == KHAOZ_CANVAS_TEXT);
            }
        }
    }
}

} // namespace khaoz::render::canvas
