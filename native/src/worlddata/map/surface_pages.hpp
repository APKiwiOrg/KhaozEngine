#pragma once

#include "surface_storage.hpp"

#include <initializer_list>
#include <string>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map {

template <typename T> using surface_result = std::variant<T, refusal>;

struct surface_slot_rect {
    std::int64_t min_x;
    std::int64_t min_z;
    std::int64_t max_x;
    std::int64_t max_z;

    bool operator==(const surface_slot_rect&) const noexcept = default;

    [[nodiscard]] bool valid() const noexcept { return min_x < max_x && min_z < max_z; }
    [[nodiscard]] bool contains(std::int64_t x, std::int64_t z) const noexcept {
        return min_x <= x && x < max_x && min_z <= z && z < max_z;
    }
    [[nodiscard]] bool contains(surface_slot_rect inner) const noexcept {
        return inner.min_x >= min_x && inner.min_z >= min_z && inner.max_x <= max_x && inner.max_z <= max_z;
    }
    [[nodiscard]] bool overlaps(surface_slot_rect other) const noexcept {
        return min_x < other.max_x && max_x > other.min_x && min_z < other.max_z && max_z > other.min_z;
    }
};

struct surface_page_key {
    std::string surface_id;
    std::int64_t slot_x;
    std::int64_t slot_z;

    [[nodiscard]] patch_key_view view() const noexcept { return {surface_id, slot_x, slot_z}; }
    bool operator==(const surface_page_key&) const noexcept = default;
};

struct index_page_ref {
    surface_slot_rect covers;
    std::string sha256;
    std::int32_t entry_count;
};

struct directory_page_ref {
    std::string surface_id;
    surface_slot_rect covers;
    std::string sha256;
};

struct surface_incident_record {
    std::string id;
    surface_page_key anchor;
};

struct surface_index_entry {
    surface_page_key key;
    surface_slot_rect cells;
    std::int32_t min_height_units;
    std::int32_t max_height_units;
    std::string payload_sha256;
    std::string semantic_sha256;
    std::vector<surface_page_key> dependencies;
    std::vector<std::string> record_ids;
    std::vector<surface_incident_record> incident_records;
    std::vector<std::string> space_ids;
    bool loaded = false;
};

template <typename Row> class surface_page_rows {
  public:
    using value_type = Row;

    explicit surface_page_rows(std::vector<Row> rows) noexcept : rows_(std::move(rows)) {}
    surface_page_rows(std::initializer_list<Row> rows) : rows_(rows) {}

    [[nodiscard]] std::span<const Row> rows() const noexcept { return rows_; }
    [[nodiscard]] std::size_t size() const noexcept { return rows_.size(); }
    [[nodiscard]] auto begin() const noexcept { return rows_.begin(); }
    [[nodiscard]] auto end() const noexcept { return rows_.end(); }

  private:
    friend class surface_storage_index;
    std::vector<Row> rows_;
};

using decoded_directory_page = surface_page_rows<index_page_ref>;
using decoded_index_page = surface_page_rows<surface_index_entry>;

[[nodiscard]] surface_result<decoded_directory_page>
decode_surface_directory(std::string_view bytes, const directory_page_ref& expected) noexcept;
[[nodiscard]] surface_result<decoded_index_page> decode_surface_index(std::string_view bytes, std::string_view surface,
                                                                      const index_page_ref& expected) noexcept;

namespace surface_detail {

struct ordinal_less {
    using is_transparent = void;
    [[nodiscard]] bool operator()(std::string_view a, std::string_view b) const noexcept;
};

struct key_less {
    using is_transparent = void;
    [[nodiscard]] bool operator()(patch_key_view a, patch_key_view b) const noexcept;
    [[nodiscard]] bool operator()(const surface_page_key& a, patch_key_view b) const noexcept {
        return (*this)(a.view(), b);
    }
    [[nodiscard]] bool operator()(patch_key_view a, const surface_page_key& b) const noexcept {
        return (*this)(a, b.view());
    }
    [[nodiscard]] bool operator()(const surface_page_key& a, const surface_page_key& b) const noexcept {
        return (*this)(a.view(), b.view());
    }
};

[[nodiscard]] bool whitespace(std::string_view text) noexcept;

} // namespace surface_detail
} // namespace khaoz::worlddata::map
