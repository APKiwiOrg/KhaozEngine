#pragma once

#include "../common/sha256.hpp"
#include "../store/version.hpp"
#include "region.hpp"

#include <array>
#include <iterator>
#include <string_view>

namespace khaoz::worlddata::tiles {

enum tile_kind : uint8_t {
    geometry_kind = 0,
    region_kind = 1,
    catalog_kind = 2,
    order_kind = 3,
    flags_kind = 4,
    manifest_kind = 5,
    source_kind = 6,
    clearance_kind = 7,
    foliage_kind = 8,
    admission_kind = 9,
    map_kind = 11,
    strays_kind = 12
};

constexpr block_key tile_key(tile_kind kind, region_coord coord = {}) { return {2, kind, coord.rx, coord.rz, 0}; }

/// Refusal field names in layer mask bit order.
inline constexpr std::array<std::string_view, 6> layer_names{"heights",      "underlay",        "overlay",
                                                             "overlayShape", "overlayRotation", "settings"};

enum class family : uint8_t { tiles, map };

struct file_region {
    uint32_t membership = KHAOZ_TILES_UNLOADED;
    bool verified_original = false;

    bool operator==(const file_region&) const = default;
};

struct file_region_entry {
    block_key key;
    file_region value;

    bool operator==(const file_region_entry&) const = default;
};

using file_region_table = ordered_table<file_region_entry>;

struct catalog_attempt {
    uint32_t count, next;
    bool operator==(const catalog_attempt&) const = default;
};

struct admission {
    tiles::family family = family::tiles;
    uint64_t lineage = 0, binding = 0, last_binding = 0;
    uint32_t selection = KHAOZ_TILES_NONE;
    std::optional<catalog_attempt> attempt;
    bool from_files = false;
    file_region_table regions;
    bool operator==(const admission&) const = default;
};

template <class T> struct tile_block final : block {
    T value{};
};
using admission_block = tile_block<admission>;

struct region_record {
    block_key key;
    std::uint32_t membership;
    const file_region* file;

    [[nodiscard]] region_coord coord() const noexcept { return {key.x, key.z}; }
};

class region_range {
  public:
    class iterator {
      public:
        using value_type = region_record;
        using difference_type = std::ptrdiff_t;

        iterator() = default;
        [[nodiscard]] region_record operator*() const noexcept;
        iterator& operator++() noexcept;
        void operator++(int) noexcept { ++*this; }
        [[nodiscard]] bool operator==(std::default_sentinel_t) const noexcept;

      private:
        friend class region_range;
        explicit iterator(const region_range& range) noexcept;
        [[nodiscard]] bool next_is_loaded() const noexcept;
        void advance() noexcept;
        void seek() noexcept;

        file_region_table::iterator at_;
        version::entry_range::iterator loaded_, sources_;
        std::optional<std::uint32_t> selected_;
        bool from_files_ = false;
    };

    [[nodiscard]] iterator begin() const noexcept { return iterator(*this); }
    [[nodiscard]] std::default_sentinel_t end() const noexcept { return {}; }

    region_range(const version& snapshot, std::optional<std::uint32_t> selected);

  private:
    const admission* state_;
    version::entry_range loaded_, sources_;
    std::optional<std::uint32_t> selected_;
};

template <class T> [[nodiscard]] const T* tile_part(const version& snapshot, tile_kind kind, region_coord coord = {}) {
    const auto* stored = dynamic_cast<const tile_block<T>*>(snapshot.find(tile_key(kind, coord)));
    return stored ? &stored->value : nullptr;
}

using requirement = khaoz_tiles_requirement;

struct admission_result {
    khaoz_tiles_admission_result value{};
    std::optional<khaoz_tiles_admission_reason> reason;
    std::string_view field;
};

[[nodiscard]] const admission* admission_of(const version& snapshot);
[[nodiscard]] const region_block* find_region(const version& snapshot, region_coord coord);
[[nodiscard]] bool is_handed_over(const version& snapshot);
[[nodiscard]] version::entry_range tile_entries(const version& snapshot, tile_kind kind);
[[nodiscard]] std::uint64_t binding_of(const version& snapshot);
[[nodiscard]] std::optional<region_record> inspect_region(const version& snapshot, region_coord coord);
[[nodiscard]] std::uint32_t state_of(const version& snapshot, region_coord coord);
[[nodiscard]] region_range regions_of(const version& snapshot);
[[nodiscard]] region_range loaded_regions(const version& snapshot);
[[nodiscard]] region_range known_regions(const version& snapshot);
[[nodiscard]] digest256 region_digest(const version& snapshot, region_coord coord);
[[nodiscard]] admission_result admit(const version& snapshot, const requirement& req);

} // namespace khaoz::worlddata::tiles
