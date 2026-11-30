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
    if (!contacts_.copy_solve_order(solve_rows_))
        return false;

    std::erase_if(solve_rows_, [&](const auto& row) { return !find_body(row.body_a) || !find_body(row.body_b); });
    std::ranges::sort(solve_rows_, {}, [](const auto& row) { return std::tie(row.step, row.island, row.order); });
    solve_islands_.clear();
    auto remaining = std::span(solve_rows_);
    while (!remaining.empty()) {
        const auto& first = remaining.front();
        const auto end = std::ranges::find_if(
            remaining, [&](const auto& row) { return row.step != first.step || row.island != first.island; });
        const auto count = size_t(end - remaining.begin());
        const auto island = remaining.first(count);
        const auto anchor = std::ranges::min(island | std::views::transform(&SolveContact::island_candidate));
        solve_islands_.push_back({{first.step, anchor}, solve_rows_.size() - remaining.size(), count});
        remaining = remaining.subspan(count);
    }

    std::ranges::sort(solve_islands_, {}, &SolveIsland::key);
    const auto rows = solve_rows_.size();
    if (pending_.solve_order.size() < rows)
        pending_.solve_order.resize(rows);
    if (completed_.solve_order.size() < rows)
        completed_.solve_order.resize(rows);
    pending_.solve_order_count = rows;
    size_t slot = 0;
    for (const auto& island : solve_islands_) {
        auto contacts = std::span(solve_rows_).subspan(island.first, island.count);
        for (size_t i = 0; i < contacts.size(); ++i) {
            const auto& row = contacts[i];
            auto& name = pending_.solve_order[slot];
            name.clear();
            append_index(name, "step", island.key.first);
            name.push_back('.');
            append_index(name, "island", island.key.second);
            name.push_back('.');
            append_index(name, "contact", i);
            name.append(".pair[");
            append_number(name, row.body_a);
            name.push_back(',');
            append_number(name, row.body_b);
            name.append("].");
            append_shape_address(name, *find_body(row.body_a), row.shape_a);
            name.push_back(':');
            append_shape_address(name, *find_body(row.body_b), row.shape_b);
            completed_.solve_order[slot].reserve(name.size());
            ++slot;
        }
    }
    return true;
}

} // namespace khaoz::physics
