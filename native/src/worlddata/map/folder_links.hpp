#pragma once

#include "canonical_text.hpp"
#include "exact_value.hpp"
#include "folder_check.hpp"
#include "folder_convert_memory.hpp"
#include "folder_rows.hpp"
#include "refusal.hpp"
#include "resource_pose.hpp"
#include "scene_bounds.hpp"
#include "scene_foliage_index.hpp"

#include <compare>
#include <cstdint>
#include <functional>
#include <initializer_list>
#include <map>
#include <memory>
#include <memory_resource>
#include <optional>
#include <set>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

class open_map;
class surface_patch;

/// The kind of a thing by the name that format 9 gives it.
[[nodiscard]] std::optional<check_kind> scene_kind(std::string_view kind) noexcept;

/// A thing of a map, by its kind and by what names it among its kind.
struct link_name {
    check_kind kind;
    std::string_view id;

    bool operator==(const link_name&) const = default;
};
[[nodiscard]] std::strong_ordering link_order(link_name a, link_name b) noexcept;
struct link_name_less {
    bool operator()(link_name a, link_name b) const noexcept { return link_order(a, b) < 0; }
};

/// The kind of the rows of a list, for every list whose rows name something or are named.
[[nodiscard]] std::optional<check_kind> kind_of_list(thing_list list) noexcept;
/// What names a row in its list. A row of plants needs the id of its layer.
[[nodiscard]] std::string name_of_row(thing_list list, const canonical_object& row, std::string_view layer = {});
/// The same from its parts.
[[nodiscard]] std::string joined_name(std::initializer_list<std::string_view> parts);

/// One name that a row of a map of format 9 holds.
struct map_link {
    /// What stands in a square: a thing of its own, or the building or object that the next one belongs to.
    link_name row;
    link_name holder;
    link_name target;
    /// The row that has the target. Nobody has it when this is empty.
    std::optional<link_name> home;
    /// The name comes with the right patch, so a reader needs no page to find it.
    bool led;
};

/// A name that has to lead back to whoever holds it.
struct link_back {
    link_name source;
    link_name target;
};

/// Paint of the map without a transform, which has to stand with the floor that it paints.
struct linked_paint {
    link_name paint;
    link_name floor;
    /// It has an indoor span, and with that a square of its own when the floor has none.
    bool spans;
};

/// The corners of something that no transform has moved.
struct exact_area {
    exact_xz lower;
    exact_xz upper;
};

/// The area of a thing or of a part of it, widened by format 9 or as it is. The format text says which one counts.
struct linked_box {
    link_name row;
    std::variant<scene_box, exact_area> area;
    /// Whether it also counts in the squares that begin or end where its box does.
    bool borders = false;
    /// Whether its rows have the mark of something turned, and with it one in its own square.
    bool turned = false;
};

/// The plants that an owner clears, as the capture of format 9 finds them.
struct linked_plants {
    /// The number of the layer, and 0 for an object in all of them together.
    std::int32_t layer;
    link_name owner;
    foliage_bounds bounds;
    /// The lower corner of a mask that has no owner in a square.
    struct own_mask {
        std::string_view id;
        square_place home;
    };
    std::optional<own_mask> mask;
};

/// A marker as it stands after the changes of its building.
struct linked_marker {
    link_name row;
    std::string_view id;
    std::string_view name;
    std::string_view role;
    std::optional<std::string_view> archetype;
    bool enabled;
    posed_point at;
};

/// Every name in a map, as the walk that renames the parts of a building finds them.
struct map_links {
    explicit map_links(conversion::conversion_memory& memory)
        : texts(&memory), links(&memory), backs(&memory), paints(&memory), boxes(&memory), markers(&memory),
          plants(&memory),
          homes(&memory), models(&memory) {}

    std::pmr::monotonic_buffer_resource texts;
    std::pmr::vector<map_link> links;
    /// How many of them the rows gave, counted one by one.
    std::uint64_t taken = 0;
    /// The links that the owner edges of format 9 go back, and the roofs that a building lists.
    std::pmr::vector<link_back> backs;
    std::pmr::vector<linked_paint> paints;
    std::pmr::vector<linked_box> boxes;
    std::pmr::vector<linked_marker> markers;
    std::pmr::vector<linked_plants> plants;
    /// The row that has a thing: itself, or the building or the object that brings it.
    std::pmr::map<link_name, link_name, link_name_less> homes;
    /// What the capture finds in use, and what stands in the files of the buildings: models and those files.
    std::pmr::set<link_name, link_name_less> models;
    /// The names that the capture of format 9 follows as well, and those that only one of the two knows.
    check_count followed;
    std::optional<check_target> unknown{};
    missing_names missing;
    resting_rows resting;
    /// Why format 9 does not capture the map, beside the names that nobody has. Then only the rows of the map itself
    /// have been read, and nothing can be compared.
    std::shared_ptr<const refusal> refused{};
};

/// An object of a map, as far as it names something.
struct linked_object {
    std::string_view id;
    std::optional<std::string_view> asset;
    std::optional<std::string_view> floor;
    std::optional<std::string_view> room;
};

/// Collects the names of one map. The patches come from whoever reads them.
class link_reader {
  public:
    link_reader(folder_budget& budget, conversion::conversion_memory& memory, const open_map& source);
    link_reader(const link_reader&) = delete;
    link_reader& operator=(const link_reader&) = delete;
    ~link_reader();

    void add_patch(const surface_patch& patch);
    void add_object(const linked_object& object);
    /// Captures the map as format 9 does and gives the names of everything in it. When format 9 stops, the names that
    /// nobody has come out of the rows themselves, and the caller is asked to add every object. Without such a name the
    /// refusal of the capture is thrown as refusal_error.
    [[nodiscard]] std::unique_ptr<map_links> finish(const std::shared_ptr<const verified_assets>& models,
                                                    const std::function<void()>& add_objects = {});

  private:
    class work;
    std::unique_ptr<work> work_;
};

} // namespace khaoz::worlddata::map
