#include "trace_fields.hpp"

#include <Jolt/Physics/Body/Body.h>
#include <Jolt/Physics/Collision/Shape/SubShapeID.h>

#include <charconv>
#include <iterator>
#include <ranges>
#include <tuple>

namespace khaoz::physics {
namespace {

void append_number(CostString& text, uint64_t value) {
    char chars[20];
    const auto [end, error] = std::to_chars(std::begin(chars), std::end(chars), value);
    if (error != std::errc{})
        std::terminate();
    text.append(std::begin(chars), end);
}

void append_index(CostString& text, std::string_view name, uint64_t index) {
    text.append(name);
    text.push_back('[');
    append_number(text, index);
    text.push_back(']');
}

} // namespace

void ContactCollector::begin_solve_order(size_t limit) {
    solve_order_.resize(limit);
    next_solve_contact_.store(0, std::memory_order_relaxed);
}

void ContactCollector::OnContactSolveOrder(uint32_t step, uint32_t island, uint32_t order, const JPH::Body& a,
                                           const JPH::Body& b, const JPH::SubShapeID& shape_a,
                                           const JPH::SubShapeID& shape_b) noexcept {
    const auto id_a = a.GetUserData(), id_b = b.GetUserData();
    if (id_a == 0 || id_b == 0 || a.GetObjectLayer() == cloth_support_layer ||
        b.GetObjectLayer() == cloth_support_layer)
        return;
    const auto index = next_solve_contact_.fetch_add(1, std::memory_order_relaxed);
    if (index >= solve_order_.size())
        return;
    const auto candidate = a.IsDynamic() && b.IsDynamic() ? std::min(id_a, id_b) : a.IsDynamic() ? id_a : id_b;
    solve_order_[index] = {step, island, order, shape_a.GetValue(), shape_b.GetValue(), id_a, id_b, candidate};
}

bool ContactCollector::copy_solve_order(CostVector<SolveContact>& records) const {
    const auto count = next_solve_contact_.load(std::memory_order_relaxed);
    if (count > solve_order_.size())
        return false;
    const auto rows = std::span(solve_order_).first(count);
    records.assign(rows.begin(), rows.end());
    return true;
}

bool World::capture_solve_order() {
    CostVector<SolveContact> ordered;
    if (!contacts_.copy_solve_order(ordered))
        return false;

    std::erase_if(ordered, [&](const auto& row) { return !find_body(row.body_a) || !find_body(row.body_b); });
    std::ranges::sort(ordered, {}, [](const auto& row) { return std::tie(row.step, row.island, row.order); });
    CostVector<std::pair<std::pair<uint32_t, uint64_t>, CostVector<CostString>>> islands;
    auto remaining = std::span(ordered);
    while (!remaining.empty()) {
        const auto& first = remaining.front();
        const auto end = std::ranges::find_if(
            remaining, [&](const auto& row) { return row.step != first.step || row.island != first.island; });
        const auto count = size_t(end - remaining.begin());
        const auto island = remaining.first(count);
        const auto anchor = std::ranges::min(island | std::views::transform(&SolveContact::island_candidate));
        CostString prefix;
        append_index(prefix, "step", first.step);
        prefix.push_back('.');
        append_index(prefix, "island", anchor);
        auto& names = islands.emplace_back(std::pair(first.step, anchor), CostVector<CostString>{}).second;
        names.reserve(count);
        for (size_t i = 0; i < island.size(); ++i) {
            const auto& row = island[i];
            const auto& a = *find_body(row.body_a);
            const auto& b = *find_body(row.body_b);
            auto& name = names.emplace_back(prefix);
            name.push_back('.');
            append_index(name, "contact", i);
            name.append(".pair[");
            append_number(name, row.body_a);
            name.push_back(',');
            append_number(name, row.body_b);
            name.append("].");
            name.append(shape_address(a, row.shape_a));
            name.push_back(':');
            name.append(shape_address(b, row.shape_b));
        }
        remaining = remaining.subspan(count);
    }

    std::ranges::sort(islands, {}, [](const auto& island) { return island.first; });
    auto& result = pending_.solve_order;
    result.clear();
    result.reserve(ordered.size());
    for (auto& item : islands)
        result.insert(result.end(), std::make_move_iterator(item.second.begin()),
                      std::make_move_iterator(item.second.end()));
    return true;
}

} // namespace khaoz::physics
