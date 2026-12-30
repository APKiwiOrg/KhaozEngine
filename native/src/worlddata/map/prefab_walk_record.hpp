#pragma once

#include "map_write.hpp"
#include "prefab_reference_edit.hpp"
#include "water_block.hpp"

#include <exception>
#include <utility>

namespace khaoz::worlddata::map::prefab_walk_detail {

struct stopped final : std::exception {
    explicit stopped(refusal&& error) noexcept : detail(std::move(error)) {}
    refusal detail;
};

struct walk {
    prefab_occurrence_visitor visitor{};
    prefab_reference_edit* edit = nullptr;

    void emit(const prefab_occurrence& value) const {
        if (auto failure = visitor.visit(visitor.context, value))
            throw stopped{std::move(*failure)};
    }

    std::string_view text(prefab_path path, std::string_view kind, std::string_view id, prefab_occurrence_role role,
                          bool space = false) const;
    patch_key_view key(prefab_path path, std::string_view name, patch_key_view value) const;
    record_ref ref(prefab_path path, std::string_view name, record_ref value, bool space = false) const;
    lattice_vertex vertex(prefab_path path, std::string_view name, lattice_vertex value) const;
    topology_record record(prefab_path path, topology_record value) const;

    std::string_view own(std::string_view value) const { return edit ? edit->memory.own(value) : value; }

    template <typename T, typename Apply>
    std::span<const T> list(std::span<const T> rows, prefab_path path, std::string_view name, Apply apply) const;

    template <typename T, typename Compare, typename Apply>
    std::span<const T> sorted(std::span<const T> rows, prefab_path path, std::string_view name, Compare compare,
                              Apply apply) const;
};

prefab_surface walk_surface(const walk& visit, prefab_path path, const prefab_surface& value);
surface_patch_view walk_patch(const walk& visit, prefab_path path, surface_patch_view value);
void walk_binding(const walk& visit, prefab_placement_binding& binding);
void walk_binding(const walk& visit, prefab_marker_binding& binding);
water_body walk_water(const walk& visit, water_body value);
int patch_order(const surface_patch& a, const surface_patch& b) noexcept;

template <typename T, typename Emit>
void in_order(std::span<const T> rows, prefab_path path, std::string_view list, Emit emit) {
    for (std::size_t index = 0; index < rows.size(); ++index)
        emit(path.at(list, index), rows[index]);
}

template <typename T, typename Compare, typename Emit>
void ordered(std::span<const T> rows, prefab_path path, std::string_view list, Compare compare, Emit emit) {
    if (rows.size() < 2 ||
        std::ranges::is_sorted(rows, [&](const T& left, const T& right) { return compare(left, right) < 0; })) {
        in_order(rows, path, list, emit);
        return;
    }
    const auto order = stable_row_order(rows, compare);
    for (std::size_t index = 0; index < order.size(); ++index)
        emit(path.at(list, index), *order[index]);
}

template <typename T, typename Apply>
std::span<const T> walk::list(std::span<const T> rows, prefab_path path, std::string_view name, Apply apply) const {
    if (!edit) {
        in_order(rows, path, name, apply);
        return rows;
    }
    auto mapped = edit->memory.allocate<T>(rows.size());
    in_order(rows, path, name, [&](prefab_path item, const T& row) {
        mapped[static_cast<std::size_t>(&row - rows.data())] = apply(item, row);
    });
    return mapped;
}

template <typename T, typename Compare, typename Apply>
std::span<const T> walk::sorted(std::span<const T> rows, prefab_path path, std::string_view name, Compare compare,
                                Apply apply) const {
    if (!edit) {
        ordered(rows, path, name, compare, apply);
        return rows;
    }
    auto mapped = edit->memory.allocate<T>(rows.size());
    auto next = mapped.begin();
    ordered(rows, path, name, compare, [&](prefab_path item, const T& row) { *next++ = apply(item, row); });
    const auto less = [&](const T& left, const T& right) { return compare(left, right) < 0; };
    if (!std::ranges::is_sorted(mapped, less)) {
        const auto order = stable_row_order(std::span<const T>(mapped), compare);
        std::vector<T> sorted;
        sorted.reserve(order.size());
        for (const auto* row : order)
            sorted.push_back(*row);
        std::ranges::copy(sorted, mapped.begin());
    }
    return mapped;
}

} // namespace khaoz::worlddata::map::prefab_walk_detail
