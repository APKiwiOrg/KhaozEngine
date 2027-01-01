#pragma once

#include "building_records.hpp"
#include "map_text.hpp"

#include <set>
#include <span>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {

struct prefab_set_records;
class scene_owners;
class scene_scan;

/// Which objects are roofs: those that the map or any standing building names, whatever a window sees of them.
class scene_roofs {
  public:
    scene_roofs() = default;
    /// Both in ordinal order. Their text outlives this.
    scene_roofs(std::vector<std::string_view> roofs, std::vector<std::string_view> missing) noexcept
        : roofs_(std::move(roofs)), missing_(std::move(missing)) {}
    [[nodiscard]] bool is_roof(std::string_view placement) const noexcept;
    /// A name without an object anywhere in the map. The scene of the building that uses it refuses.
    [[nodiscard]] bool is_missing(std::string_view name) const noexcept;

  private:
    std::vector<std::string_view> roofs_;
    std::vector<std::string_view> missing_;
};

/// The names that a capture has read so far. Their text belongs to the owners, which outlive the index.
class scene_roof_names {
  public:
    void add(std::span<const prefab_reference> names, scene_owners& owners, scene_scan& scan);
    /// Keeps the names of standing objects. The name of an object that went with its building counts for nothing.
    [[nodiscard]] scene_roofs finish(const prefab_set_records* prefabs, const scene_owners& owners);
    [[nodiscard]] const std::set<std::string_view, ordinal_less>& names() const noexcept { return names_; }

  private:
    std::set<std::string_view, ordinal_less> names_;
};

} // namespace khaoz::worlddata::map
