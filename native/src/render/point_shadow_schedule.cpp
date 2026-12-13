#include "point_shadow_schedule.hpp"

#include <algorithm>
#include <cstddef>
#include <tuple>

namespace khaoz::render {
namespace {

bool request_less(const point_shadow_request& a, const point_shadow_request& b) noexcept {
    if (a.is_static() != b.is_static())
        return a.is_static();
    if (!a.is_static()) {
        if (const int distance = compare_shadow_distance(a.distance_squared, b.distance_squared); distance != 0)
            return distance < 0;
    }
    return std::tie(a.key, a.source->index) < std::tie(b.key, b.source->index);
}

bool transient_less(const point_shadow_request& a, const point_shadow_request& b) noexcept {
    if (const int distance = compare_shadow_distance(a.distance_squared, b.distance_squared); distance != 0)
        return distance < 0;
    return std::tie(a.key, a.source->index) < std::tie(b.key, b.source->index);
}

} // namespace

void point_shadow_schedule::prepare(const point_shadow_history& current, const khaoz_render_frame_view& view,
                                    const khaoz_render_point_shadow_settings& settings,
                                    std::span<const point_shadow_source> sources, point_shadow_casters& casters,
                                    uint32_t transient_rows) {
    history_ = current;
    ++history_.frame;
    history_.static_requests = 0;
    history_.transient_demand = 0;
    diagnostics = {};
    requests_.clear();
    rows_.clear();

    if (sources.empty()) {
        history_.slots.release_unrequested(history_.frame);
        return;
    }
    history_.layout_pending = true;
    for (const auto& source : sources) {
        requests_.push_back(make_point_shadow_request(source, view));
        history_.static_requests += static_cast<uint32_t>(requests_.back().is_static());
    }
    if (history_.slots.size() == 0)
        return;

    std::ranges::sort(requests_, request_less);
    work_.assign(requests_.size(), point_base_work::none);
    selected_.assign(requests_.size(), 0);
    base_.clear();
    transient_.clear();

    acquire(casters);
    choose_base(settings);
    choose_transient(transient_rows);
    prepare_rows();
}

void point_shadow_schedule::finish(bool draw_rows) noexcept {
    if (!draw_rows) {
        rows_.clear();
        diagnostics.dynamic_renders = 0;
        diagnostics.transient_rows_rendered = 0;
        for (auto& request : requests_)
            request.transient_row = -1;
    }
    for (const auto& row : rows_) {
        if (row.transient)
            continue;
        const auto& request = requests_[row.request];
        const auto work = work_[row.request];
        auto& slot = history_.slots.at(request.row);
        const bool fallback = work == point_base_work::fallback;
        diagnostics.rigid_fallback_rows += static_cast<uint32_t>(fallback);
        diagnostics.rigid_transition_rows += static_cast<uint32_t>(work == point_base_work::transition);
        diagnostics.static_rebuilds += static_cast<uint32_t>(request.is_static() && work == point_base_work::none);
        slot.dirty = false;
        slot.rendered = true;
        slot.rendered_frame = history_.frame;
        if (request.is_static()) {
            slot.static_content = request.signature;
            slot.contains_moving = fallback;
        }
    }
    for (const auto& request : requests_)
        if (request.row >= 0 && history_.slots.at(request.row).rendered)
            ++diagnostics.shadowed_lights;
    history_.slots.release_unrequested(history_.frame);
    diagnostics.slots_in_use = history_.slots.in_use();
}

void point_shadow_schedule::acquire(point_shadow_casters& casters) {
    auto& slots = history_.slots;
    slots.release_dynamic();
    for (auto& request : requests_)
        request.row = slots.touch(request, history_.frame);
    for (auto& request : requests_)
        if (request.row < 0)
            request.row = slots.acquire(request, history_.frame);

    for (std::size_t i = 0; i < requests_.size(); ++i) {
        auto& request = requests_[i];
        if (request.row < 0 || !request.is_static())
            continue;
        casters.classify(request);
        auto& slot = slots.at(request.row);
        slot.dirty |= slot.signature != request.signature;
        slot.signature = request.signature;
        if (slot.rendered && slot.dirty && requires_point_transition(slot, request))
            work_[i] = point_base_work::transition;
    }
}

void point_shadow_schedule::choose_base(const khaoz_render_point_shadow_settings& settings) {
    const auto& slots = history_.slots;
    while (base_.size() < settings.static_budget) {
        auto oldest = requests_.size();
        for (std::size_t i = 0; i < requests_.size(); ++i) {
            const auto& request = requests_[i];
            if (!request.is_static() || request.row < 0 || work_[i] != point_base_work::none || selected_[i] != 0)
                continue;
            const auto& slot = slots.at(request.row);
            if (slot.dirty &&
                (oldest == requests_.size() || slot.rendered_frame < slots.at(requests_[oldest].row).rendered_frame))
                oldest = i;
        }
        if (oldest == requests_.size())
            break;
        selected_[oldest] = 1;
        base_.push_back(oldest);
    }
    for (std::size_t i = 0; i < requests_.size() && diagnostics.dynamic_renders < settings.dynamic_budget; ++i) {
        const auto& request = requests_[i];
        if (!request.is_static() && request.row >= 0 && slots.at(request.row).dirty) {
            selected_[i] = 1;
            base_.push_back(i);
            ++diagnostics.dynamic_renders;
        }
    }
}

void point_shadow_schedule::choose_transient(uint32_t capacity) {
    for (std::size_t i = 0; i < requests_.size(); ++i) {
        const auto& request = requests_[i];
        if (request.row >= 0 && request.is_static() && request.touches_moving &&
            (history_.slots.at(request.row).rendered || selected_[i] != 0))
            transient_.push_back(i);
    }
    history_.transient_demand = static_cast<uint32_t>(transient_.size());
    diagnostics.transient_demand = history_.transient_demand;
    std::ranges::sort(transient_,
                      [&](std::size_t a, std::size_t b) { return transient_less(requests_[a], requests_[b]); });
    transient_.resize(std::min<std::size_t>(capacity, transient_.size()));
    diagnostics.transient_rows_rendered = static_cast<uint32_t>(transient_.size());
    for (std::size_t i = 0; i < transient_.size(); ++i)
        requests_[transient_[i]].transient_row = static_cast<int>(i);
}

void point_shadow_schedule::prepare_rows() {
    auto& slots = history_.slots;
    for (std::size_t i = 0; i < requests_.size(); ++i) {
        const auto& request = requests_[i];
        if (request.row < 0 || !request.is_static())
            continue;
        auto& slot = slots.at(request.row);
        if (!slot.rendered && selected_[i] == 0)
            continue;
        const auto work = plan_point_base(slot, request);
        work_[i] = work;
        if (work != point_base_work::none && selected_[i] == 0)
            base_.push_back(i);
    }

    for (const auto i : base_) {
        const auto& request = requests_[i];
        const auto work = work_[i];
        const bool fallback = work == point_base_work::fallback;
        const bool pure = request.is_static() && !fallback;
        rows_.push_back(
            {i, static_cast<uint32_t>(request.row), pure ? point_caster_layer::still : point_caster_layer::all});
    }
    for (const auto i : transient_)
        rows_.push_back({i, static_cast<uint32_t>(requests_[i].transient_row), point_caster_layer::moving, true});
}

} // namespace khaoz::render
