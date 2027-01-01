#pragma once

#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

namespace map_random {

struct asset_file {
    std::string path;
    std::string text;
};

struct prefab_variant {
    std::string id;
    std::string digest;
    std::string manifest_digest;
    std::vector<asset_file> files;
    std::string suppressed_support_digest;
    bool map_floor_beam = false;
};

/// The seeds from here on put the outdoor room far away from the ground that names it.
inline constexpr std::uint64_t first_far_seed = 80;
/// The seeds from here on have a patch of ground in each square and a second floor beside it.
inline constexpr std::uint64_t first_full_seed = 88;

constexpr bool has_far_outdoors(std::uint64_t seed) { return seed >= first_far_seed && seed < first_full_seed; }
constexpr bool has_full_ground(std::uint64_t seed) { return seed >= first_full_seed; }

class linked_prefabs {
  public:
    linked_prefabs();
    [[nodiscard]] const prefab_variant* for_seed(std::uint64_t seed) const;

  private:
    prefab_variant chain_;
    prefab_variant strip_;
    prefab_variant overlap_;
    prefab_variant beam_;
};

struct resource_rename {
    std::string_view from;
    std::string_view to;
};

[[nodiscard]] std::vector<asset_file> renamed_resource_files(const resource_rename& names);

} // namespace map_random
