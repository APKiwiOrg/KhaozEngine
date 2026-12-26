#include "point_shadow_slots.hpp"

#include <algorithm>
#include <cstddef>

namespace khaoz::render {

void point_shadow_slots::install(uint32_t rows) noexcept {
    if (rows_ != rows) {
        entries_ = {};
        rows_ = rows;
        return;
    }
    for (auto& slot : this->rows()) {
        if (slot.mode == 0)
            continue;
        slot.dirty = true;
        slot.rendered = false;
        slot.signature = 0;
        slot.known = false;
    }
}

void point_shadow_slots::release_dynamic() noexcept {
    for (auto& slot : rows())
        if (slot.mode == KHAOZ_RENDER_POINT_SHADOW_DYNAMIC)
            slot = {};
}

void point_shadow_slots::release_unrequested(uint64_t frame) noexcept {
    for (auto& slot : rows())
        if (slot.requested != frame)
            slot = {};
}

int point_shadow_slots::touch(const point_shadow_request& request, uint64_t frame) noexcept {
    const auto mode = request.source->light.shadow_mode;
    for (uint32_t i = 0; i < rows_; ++i) {
        auto& slot = entries_[i];
        if (slot.mode != mode || slot.key != request.key)
            continue;
        slot.requested = frame;
        slot.dirty |= mode == KHAOZ_RENDER_POINT_SHADOW_DYNAMIC;
        return static_cast<int>(i);
    }
    return -1;
}

int point_shadow_slots::acquire(const point_shadow_request& request, uint64_t frame) noexcept {
    if (const int owned = touch(request, frame); owned >= 0)
        return owned;
    int free = -1;
    int evict = -1;
    for (uint32_t i = 0; i < rows_; ++i) {
        const auto& slot = entries_[i];
        if (slot.mode == 0) {
            free = static_cast<int>(i);
            break;
        }
        if (slot.requested != frame && (evict < 0 || slot.requested < at(evict).requested))
            evict = static_cast<int>(i);
    }
    const int found = free >= 0 ? free : evict;
    if (found >= 0)
        at(found) = {.key = request.key, .mode = request.source->light.shadow_mode, .requested = frame, .dirty = true};
    return found;
}

uint32_t point_shadow_slots::in_use() const noexcept {
    return static_cast<uint32_t>(
        std::ranges::count_if(std::span{entries_}.first(rows_), [](const auto& slot) { return slot.mode != 0; }));
}

bool requires_point_transition(const point_shadow_slot& slot, const point_shadow_request& request) noexcept {
    return slot.known && slot.key == request.key &&
           (slot.contains_transient || ((request.touches_moving || slot.previously_moving) &&
                                        (slot.dirty || slot.static_content != request.signature)));
}

point_base_work plan_point_base(point_shadow_slot& slot, const point_shadow_request& request) noexcept {
    if (!slot.rendered || !slot.known) {
        slot.known = true;
        slot.contains_transient = false;
        slot.previously_moving = false;
        slot.static_content = 0;
    }
    // A row that never held a skin keeps its map without one. Only a mover makes it take transient casters.
    const bool fallback =
        request.transient_row < 0 && (request.touches_moving || (slot.contains_transient && request.touches_skinned));
    const bool transition = slot.rendered && requires_point_transition(slot, request);
    slot.previously_moving = request.touches_moving;
    if (fallback)
        return point_base_work::fallback;
    return transition ? point_base_work::transition : point_base_work::none;
}

} // namespace khaoz::render
