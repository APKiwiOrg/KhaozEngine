#pragma once

#include "building_records.hpp"

#include <concepts>
#include <cstddef>
#include <span>

namespace khaoz::worlddata::map {

class roof_reference_view {
  public:
    roof_reference_view() noexcept = default;

    template <typename Rows>
        requires std::constructible_from<std::span<const prefab_reference>, const Rows&>
    roof_reference_view(const Rows& rows) noexcept : authored_(rows) {}

    [[nodiscard]] static roof_reference_view resolved(std::span<const std::string_view> ids,
                                                      std::string_view kind = "Placement") noexcept {
        roof_reference_view view;
        view.resolved_ = ids;
        view.kind_ = kind;
        return view;
    }

    [[nodiscard]] std::size_t size() const noexcept { return authored_.size() + resolved_.size(); }
    [[nodiscard]] bool empty() const noexcept { return size() == 0; }
    [[nodiscard]] prefab_reference operator[](std::size_t index) const noexcept {
        if (authored_.empty())
            return {"World", kind_, resolved_[index]};
        return authored_[index];
    }

    struct iterator {
        using value_type = prefab_reference;
        using difference_type = std::ptrdiff_t;

        const roof_reference_view* view{};
        std::size_t index{};

        [[nodiscard]] prefab_reference operator*() const noexcept { return (*view)[index]; }
        iterator& operator++() noexcept {
            ++index;
            return *this;
        }
        void operator++(int) noexcept { ++index; }
        bool operator==(const iterator&) const noexcept = default;
    };

    [[nodiscard]] iterator begin() const noexcept { return {this, 0}; }
    [[nodiscard]] iterator end() const noexcept { return {this, size()}; }

  private:
    std::span<const prefab_reference> authored_;
    std::span<const std::string_view> resolved_;
    std::string_view kind_;
};

struct roof_id_range {
    std::uint32_t first;
    std::uint32_t count;

    [[nodiscard]] std::span<const std::string_view> select(std::span<const std::string_view> ids) const noexcept {
        return ids.subspan(first, count);
    }
};

struct compact_roof_group {
    std::string_view id;
    roof_id_range rooms;
};

struct compact_roof_link {
    std::string_view id;
    std::string_view roof;
    roof_id_range rooms;
    roof_id_range groups;
    float above_y;
};

struct roof_group_view {
    std::string_view id;
    roof_reference_view rooms;
};

struct roof_link_view {
    std::string_view id;
    prefab_reference roof;
    roof_reference_view rooms;
    roof_reference_view groups;
    float above_y;
};

inline roof_group_view roof_row(const prefab_roof_group& row) noexcept { return {row.id, row.rooms}; }
inline roof_link_view roof_row(const prefab_roof_link& row) noexcept {
    return {row.id, row.roof, row.rooms, row.groups, row.above_y};
}

inline roof_group_view roof_row(const compact_roof_group& row, std::span<const std::string_view> ids) noexcept {
    return {row.id, roof_reference_view::resolved(row.rooms.select(ids), "Record")};
}

inline roof_link_view roof_row(const compact_roof_link& row, std::span<const std::string_view> ids) noexcept {
    return {row.id,
            {"World", "Placement", row.roof},
            roof_reference_view::resolved(row.rooms.select(ids), "Record"),
            roof_reference_view::resolved(row.groups.select(ids), "RoofGroup"),
            row.above_y};
}

template <typename Authored, typename Compact, typename View> class roof_rows_view {
  public:
    roof_rows_view() noexcept = default;

    template <typename Rows>
        requires std::constructible_from<std::span<const Authored>, const Rows&>
    roof_rows_view(const Rows& rows) noexcept : authored_(rows) {}

    roof_rows_view(std::span<const Compact> rows, std::span<const std::string_view> ids) noexcept
        : compact_(rows), ids_(ids) {}

    [[nodiscard]] std::size_t size() const noexcept { return authored_.size() + compact_.size(); }
    [[nodiscard]] bool empty() const noexcept { return size() == 0; }
    [[nodiscard]] View operator[](std::size_t index) const noexcept {
        return authored_.empty() ? roof_row(compact_[index], ids_) : roof_row(authored_[index]);
    }

    struct iterator {
        const roof_rows_view* view;
        std::size_t index;

        [[nodiscard]] View operator*() const noexcept { return (*view)[index]; }
        void operator++() noexcept { ++index; }
        bool operator==(const iterator&) const noexcept = default;
    };

    [[nodiscard]] iterator begin() const noexcept { return {this, 0}; }
    [[nodiscard]] iterator end() const noexcept { return {this, size()}; }

  private:
    std::span<const Authored> authored_;
    std::span<const Compact> compact_;
    std::span<const std::string_view> ids_;
};

struct roof_intent_view {
    roof_reference_view roofs;
    roof_rows_view<prefab_roof_group, compact_roof_group, roof_group_view> groups;
    roof_rows_view<prefab_roof_link, compact_roof_link, roof_link_view> links;
};

} // namespace khaoz::worlddata::map
