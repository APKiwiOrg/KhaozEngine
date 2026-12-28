#pragma once

#include "map_write.hpp"
#include "prefab_walk.hpp"

#include <exception>
#include <utility>

namespace khaoz::worlddata::map::prefab_walk_detail {

struct stopped : std::exception {
    explicit stopped(refusal value) noexcept : detail(std::move(value)) {}

    refusal detail;
};

struct walk {
    prefab_occurrence_visitor visitor;

    void emit(const prefab_occurrence& value) const {
        if (auto failure = visitor.visit(visitor.context, value))
            throw stopped{std::move(*failure)};
    }

    void text(prefab_path path, std::string_view kind, std::string_view id, prefab_occurrence_role role,
              bool space = false) const;
    void key(prefab_path path, std::string_view name, patch_key_view value) const;
    void ref(prefab_path path, std::string_view name, record_ref value, bool space = false) const;
    void vertex(prefab_path path, std::string_view name, const lattice_vertex& value) const;
    void record(prefab_path path, const topology_record& value) const;
};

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

} // namespace khaoz::worlddata::map::prefab_walk_detail
