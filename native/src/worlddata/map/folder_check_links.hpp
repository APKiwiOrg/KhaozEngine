#pragma once

#include "folder_links.hpp"
#include "folder_pages.hpp"
#include "folder_rows.hpp"
#include "folder_settings.hpp"

#include <array>
#include <cstdint>
#include <map>
#include <memory_resource>
#include <optional>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map::check {

/// Where the things of a finished map stand, and what its pages say about that.
class folder_places {
  public:
    explicit folder_places(conversion::conversion_memory& memory)
        : texts_(&memory), homes_(&memory), used_(&memory), reached_(&memory), names_(&memory), backs_(&memory),
          plants_(&memory) {}

    void add_settings(const folder_settings& settings);
    /// A row of a square, with the name of its plant layer when it has one.
    void add_row(thing_list list, std::string_view row, square_place square, std::string_view layer = {});
    void add_patch(const surface_patch& patch, square_place square);
    void add_chunk(std::string_view layer, square_place square);
    void add_reach(const reach_page& page);

    /// Counts what the pages have to say about the names in the old map, and gives the first thing that is not so.
    [[nodiscard]] std::optional<check_failure> compare(const map_links& links, check_report& report);

  private:
    struct stand {
        link_name thing;
        square_place square;
        /// For a row of map.json the floor or the layer whose squares use it.
        std::optional<link_name> used_with{};
        /// The patch of a record, and a patch itself.
        std::string_view patch{};
    };
    struct used_square {
        link_name by;
        square_place square;

        bool operator==(const used_square&) const = default;
    };
    struct page_name {
        square_place square;
        square_place home;
        link_name target;
        link_name source;

        bool operator==(const page_name&) const = default;
    };
    struct reached {
        link_name thing;
        square_place square;
        square_place home;
        /// The patch of the anchor, empty without one.
        std::string_view patch;
        /// In whole centimetres: the lower and the upper corner.
        std::array<std::int64_t, 4> box;
    };
    struct cleared {
        std::int32_t layer;
        link_name owner;
        std::optional<std::string_view> mask;
        square_place square;
        square_place home;
        foliage_bounds bounds;
    };
    using name_list = std::pmr::vector<page_name>;

    [[nodiscard]] std::string_view text(std::string_view value);
    [[nodiscard]] const stand* find(link_name thing) const;
    void sort();
    /// The first thing that only one of the two maps has.
    [[nodiscard]] std::optional<check_failure> compare_things(const map_links& links, check_report& report) const;
    [[nodiscard]] bool stands_in(link_name row, square_place square) const;
    /// What the pages have to say about a name. False when one of the two rows is on no page.
    [[nodiscard]] bool expect(const map_link& link, name_list& names, name_ways& ways) const;
    [[nodiscard]] bool expect_back(const map_links& links, const link_back& back, name_list& backs) const;
    [[nodiscard]] std::optional<check_failure> compare_names(check_kind kind, name_list& expected, name_list& found,
                                                             const map_links& links, check_report& report) const;
    [[nodiscard]] std::optional<check_failure> compare_boxes(const map_links& links, check_report& report) const;
    [[nodiscard]] std::optional<check_failure> compare_plants(const map_links& links, check_report& report);

    std::pmr::monotonic_buffer_resource texts_;
    std::pmr::vector<stand> homes_;
    std::pmr::vector<used_square> used_;
    std::pmr::vector<reached> reached_;
    name_list names_;
    name_list backs_;
    std::pmr::vector<cleared> plants_;
};

} // namespace khaoz::worlddata::map::check
