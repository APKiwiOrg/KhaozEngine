#pragma once

#include "building_records.hpp"
#include "map_text.hpp"

#include <cstdint>
#include <set>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

struct prefab_set_records;
class scene_owners;
class scene_scan;

/// Which objects are roofs: those that the map or any standing building names, whatever a window sees of them.
class scene_roofs {
  public:
    [[nodiscard]] bool is_roof(std::string_view placement) const noexcept;
    /// A name without an object anywhere in the map. The scene of the building that uses it refuses.
    [[nodiscard]] bool is_missing(std::string_view name) const noexcept;

  private:
    friend class scene_roof_names;

    std::vector<std::string_view> roofs_;
    std::vector<std::string> missing_;
};

/// The names that a capture has read so far.
class scene_roof_names {
  public:
    static constexpr std::uint64_t name_bytes = 64;

    void add(std::span<const prefab_reference> names, scene_scan& scan);
    /// Keeps the names of standing objects. The name of an object that went with its building counts for nothing.
    [[nodiscard]] scene_roofs finish(const prefab_set_records* prefabs, const scene_owners& owners) const;

  private:
    std::set<std::string, ordinal_less> names_;
};

} // namespace khaoz::worlddata::map
