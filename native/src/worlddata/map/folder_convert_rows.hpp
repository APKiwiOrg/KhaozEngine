#pragma once

#include "canonical_text.hpp"
#include "folder_convert.hpp"
#include "folder_convert_memory.hpp"
#include "folder_convert_outlines.hpp"
#include "map_root.hpp"
#include "map_text.hpp"
#include "normal_form.hpp"
#include "resource_transforms.hpp"
#include "surface_patch.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <deque>
#include <exception>
#include <map>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {
struct map_links;
struct map_tile_lists;
} // namespace khaoz::worlddata::map

namespace khaoz::worlddata::map::conversion {

struct conversion_refused final : std::exception {
    explicit conversion_refused(convert_failure answer) noexcept : detail(std::move(answer)) {}
    convert_failure detail;
};

struct integer_member {
    std::string_view name;
    std::int64_t value;
};

[[nodiscard]] convert_failure failure(convert_fault fault, std::string_view kind, std::string_view name,
                                      std::optional<square_place> square = {}) noexcept;
[[noreturn]] void refuse(convert_fault fault, std::string_view kind, std::string_view name,
                         std::optional<square_place> square = {});
[[noreturn]] void unreadable(const refusal& cause, std::string_view kind, std::string_view name);

/// The kind and the name of a row or of a thing, with or without their quotes.
struct named {
    std::string_view kind;
    std::string_view name;
};
/// Refuses a row because of the thing that it names.
[[noreturn]] void refuse_target(convert_fault fault, named row, named target, std::optional<square_place> square = {});
/// The key that a row holds. The text of its surface goes into the string.
[[nodiscard]] patch_key_view key_from(std::string_view row, std::string& surface);
/// A patch as a person reads it.
[[nodiscard]] std::string patch_name(patch_key_view key);

void charge(folder_budget& budget, std::uint64_t bytes);

template <typename Write> std::string text_of(const fp::FpScope& scope, const Write& write, std::size_t reserve = 0) {
    std::string text;
    if (reserve != 0)
        text.reserve(reserve);
    form_writer out(scope, text, member_order::written);
    write(out);
    if (!out.finite())
        refuse(convert_fault::unreadable_source, "number", {});
    return text;
}

/// A member of the map with the type that format 9 gives it, or its default text when the map does not have it.
[[nodiscard]] std::string typed_member(const fp::FpScope& scope, const map_root& root, std::string_view name);

struct row_order {
    std::int64_t number = 0;
    std::array<std::string_view, 3> names{"\"\"", "\"\"", "\"\""};
};

struct thing_row {
    square_place square;
    thing_list list;
    std::string_view text;
    row_order order;
};

struct patch_row {
    surface_page_key key;
    std::string_view text;
    digest256 sha256;
};

struct plant_chunk {
    square_place region;
    std::int32_t layer;
    plant_row row;
};

struct patch_piece_row {
    square_place square;
    std::string_view text;
    std::size_t patch_order;
};

class rows {
    using name_key = std::pair<std::string_view, std::string_view>;

  public:
    rows(const fp::FpScope& scope, folder_budget& budget, const map_root& root);

    [[nodiscard]] std::string_view keep(std::string text);
    [[nodiscard]] std::string_view root_member(std::string_view name);
    [[nodiscard]] std::string_view block(std::string_view name, const root_block* value);
    [[nodiscard]] std::string_view omit(std::string_view row, std::span<const std::string_view> names);
    /// A row whose last member is a list of tags that is not there, with the empty list. C# saves tags that are null
    /// without the member, and reads an empty list out of that.
    [[nodiscard]] std::string_view with_no_tags(std::string_view row);
    /// The row with other values for members that it has.
    [[nodiscard]] std::string_view replaced(std::string_view row, std::span<const canonical_member> values);
    [[nodiscard]] std::string_view prefix(std::string_view row, integer_member member);

    void put(thing_list list, std::string_view row, square_place square);
    void add_home(std::string_view kind, std::string_view id, square_place square);
    [[nodiscard]] square_place home(named owner, named row) const;
    [[nodiscard]] std::optional<square_place> find_home(named owner) const;
    /// Gives each row its square when it has one.
    void add_squares(std::span<missing_name> names) const;
    [[nodiscard]] square_place home_of(const canonical_object& reference, named row) const;
    [[nodiscard]] const standalone_transform* transform_of(std::string_view kind, std::string_view id) const;
    [[nodiscard]] std::optional<effective_transform> pose(std::string_view kind, std::string_view id) const;

    /// Who brings the things that stand in no row. It has to outlive the routing.
    void know(const map_links* links) noexcept { links_ = links; }
    void check_settings();
    void add_patch(const surface_patch& patch, const surface_index_entry* index = nullptr);
    /// Comes after the last patch, and before the next two.
    void order_patches();
    /// Compares the digest of every floor with its patches. Nothing when all of them fit.
    [[nodiscard]] std::shared_ptr<const std::vector<changed_floor>> changed_floors() const;
    void route_patches();
    void route_things();
    void route_tiles(const map_tile_lists& lists);
    [[nodiscard]] std::string settings();
    void order_things();

    const fp::FpScope& scope;
    folder_budget& budget;
    const map_root& root;
    std::vector<footprint_move> moved_footprints;
    conversion_memory memory;
    std::pmr::vector<thing_row> things{&memory};
    std::pmr::vector<patch_piece_row> ground{&memory};
    std::pmr::vector<plant_chunk> plants{&memory};

  private:
    /// A floor of the map by the exact bytes of its row and of its id, and by its plain id.
    struct floor_row {
        std::string_view text;
        std::string_view id;
        std::string_view quoted_id;
    };

    [[nodiscard]] std::pmr::vector<std::string_view> items(std::string_view text);
    void classify_surfaces();
    /// Gives a square to all paint without a transform whose floor has one.
    void place_paint(std::pmr::vector<floor_row> paint);
    void assign_floor(const floor_row& floor, square_place square);
    /// The square of the first slot of a floor, or nothing when it has no patch.
    [[nodiscard]] std::optional<square_place> first_patch_square(std::string_view floor) const;
    /// The square of the patch in which the parent room of an indoor floor is anchored.
    [[nodiscard]] square_place room_square(const floor_row& floor) const;
    void add_patch_rows();
    void add_prefabs();
    void add_intent();
    void add_water();
    void add_areas();
    void add_foliage();
    /// The row of an attachment or of a transform, with new pins when it holds an outline that moves.
    [[nodiscard]] std::string_view attachment_row(std::string_view row);
    [[nodiscard]] std::string_view attached_outline(std::string_view child, const moved_outline& outline,
                                                    std::string_view placement);
    [[nodiscard]] std::string_view transform_row(std::string_view row);
    [[nodiscard]] bool settings_surface_owner(const canonical_object& owner) const;
    [[nodiscard]] std::pmr::vector<std::string_view> settings_owners(const canonical_object& layer);

    [[nodiscard]] square_place slot_square(patch_key_view key) const;
    [[nodiscard]] square_place patch_square(patch_key_view key) const;
    [[nodiscard]] square_place position_of(const canonical_object& position, std::string_view kind,
                                           std::string_view subject) const;
    [[nodiscard]] square_place moved_position(const canonical_object& position, std::string_view kind,
                                              std::string_view subject) const;

    std::pmr::deque<std::string> texts_{&memory};
    std::pmr::map<name_key, square_place> homes_{&memory};
    std::pmr::map<name_key, square_place> bound_homes_{&memory};
    /// The objects whose names a retired transfer keeps, by their quoted ids.
    std::pmr::map<std::string_view, square_place> gone_{&memory};
    std::pmr::map<name_key, const standalone_transform*> transforms_{&memory};
    moved_outlines outlines_{budget, memory};
    std::pmr::map<std::string_view, const root_frame*, std::less<>> frames_{&memory};
    std::pmr::map<std::string_view, square_place, std::less<>> floors_{&memory};
    std::pmr::map<std::string_view, square_place, std::less<>> storeys_{&memory};
    std::pmr::vector<patch_row> patches_{&memory};
    const map_links* links_ = nullptr;
    std::string_view assets_;
    std::string_view mark_;
    std::string_view prefabs_;
    std::string_view intent_;
    std::string_view foliage_;
};

[[nodiscard]] square_place square_at(double x, double z, std::string_view kind, std::string_view name);
[[nodiscard]] std::string_view field(std::string_view object, std::string_view name);
[[nodiscard]] std::string_view inside(std::string_view text);

} // namespace khaoz::worlddata::map::conversion
