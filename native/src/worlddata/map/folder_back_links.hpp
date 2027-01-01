#pragma once

#include "folder_back_entry.hpp"
#include "folder_convert_memory.hpp"
#include "scene_dependencies.hpp"

#include <memory_resource>
#include <set>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::map {

struct square_pieces;
struct name_table;
class row_form;

/// Collects reverse dependencies and looks up only the home of each target.
class folder_back_links {
  public:
    folder_back_links(const fp::FpScope& scope, folder_budget& budget)
        : scope_(scope), budget_(budget), memory_(budget) {}

    void add_standalone(const square_pieces& square, const row_form& form);
    /// Called while enumerating a building or the resources attached to a placement.
    void add_grouped(const prefab_child& child, square_place home);
    void add_roofs(std::string_view id, square_place home, std::span<const prefab_reference> roofs);
    void add_paint(thing_kind kind, std::string_view owner, square_place home, std::string_view target);

    [[nodiscard]] std::span<const back_entry> finish(const name_table& names);
    [[nodiscard]] std::uint64_t held() const noexcept { return memory_.held(); }

  private:
    struct resource_key {
        thing_kind kind;
        std::string_view id;

        auto operator<=>(const resource_key&) const = default;
    };
    struct dependency {
        resource_key target;
        resource_key source;
        square_place home;
        bool paint = false;
    };

    [[nodiscard]] std::string_view keep(std::string_view text);
    [[nodiscard]] std::string_view quoted(std::string_view text);
    void add_source(const prefab_child& child, resource_key key, square_place home);

    const fp::FpScope& scope_;
    folder_budget& budget_;
    conversion::conversion_memory memory_;
    std::pmr::set<std::pmr::string, std::less<>> texts_{&memory_};
    std::pmr::vector<dependency> dependencies_{&memory_};
    std::pmr::vector<back_entry> links_{&memory_};
};

} // namespace khaoz::worlddata::map
