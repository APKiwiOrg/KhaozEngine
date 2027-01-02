#pragma once

#include "floor_places.hpp"
#include "folder_reading.hpp"
#include "folder_row_form.hpp"
#include "folder_square_ground.hpp"
#include "scene_source.hpp"

#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

/// A patch holds ground, paint, rooms and the materials of its walls, and a reader takes it as a whole.
constexpr auto patch_parts =
    square_parts(square_part::ground) | square_part::rooms | square_part::looks | square_part::paint;

/// Everything that stands in a square, without its ground. A building takes all of it.
constexpr auto thing_parts = square_parts(square_part::solid) | square_part::water | square_part::rooms |
                             square_part::looks | square_part::lights | square_part::game;

/// The plant file of one layer in one region.
struct plants_place {
    square_place region;
    std::int32_t layer;
};

/// What has to be read before a question has an answer. It is never the answer "nothing there".
struct not_loaded {
    std::vector<square_place> squares{};
    /// Squares for which nobody has read the page of their region, or what reaches into them.
    std::vector<square_place> reach{};
    /// Plain names whose squares nobody has looked up.
    std::vector<std::string> names{};
    /// Layers of which nobody has read the plants in a region.
    std::vector<plants_place> plants{};

    [[nodiscard]] bool any() const noexcept {
        return !squares.empty() || !reach.empty() || !names.empty() || !plants.empty();
    }
    [[nodiscard]] std::size_t places() const noexcept { return squares.size() + reach.size(); }
    /// Takes over everything that another question waits for.
    void add(const not_loaded& other);
};

template <typename Value> using row_answer = std::variant<Value, not_loaded>;

/// The squares of everything that a scene can find in a box. Every question about a box takes them from here.
[[nodiscard]] square_window squares_touched(const scene_box& box) noexcept;
/// The squares that a patch covers, from its box and the scale of its floor. A record that touches the patch stands in
/// one of them or has a row there.
[[nodiscard]] square_window squares_under(const scene_box& patch, double scale) noexcept;

/// Whether the box of a row touches a box. A scene widens the box of a thing by one step and one rounding, which a row
/// of something that nothing has moved does not.
[[nodiscard]] bool reaches(const reach_entry& row, const scene_box& box) noexcept;

/// The answers of a map folder to the questions of a scene about the ground of the map, out of the squares that are
/// loaded. It loads nothing.
class folder_scene_rows {
  public:
    /// All of them outlive this. The budget keeps the charge for what is decoded.
    folder_scene_rows(const map_folder& map, const map_root& root, folder_reading& reading, folder_budget& budget);
    folder_scene_rows(const folder_scene_rows&) = delete;
    folder_scene_rows& operator=(const folder_scene_rows&) = delete;
    ~folder_scene_rows() { budget_.release(charged_); }

    [[nodiscard]] row_answer<const map_surface*> surface(std::string_view id);
    [[nodiscard]] row_answer<const folder_patch*> patch(patch_key_view key);
    [[nodiscard]] row_answer<const folder_patch*> record(std::string_view id);
    [[nodiscard]] row_answer<const standalone_transform*> pose(scene_dependency_key key);
    [[nodiscard]] row_answer<const prefab_storey*> storey(std::string_view id);
    /// Every patch of a floor that stands in a square as a whole.
    [[nodiscard]] row_answer<std::vector<const folder_patch*>> patches_of(std::string_view surface);
    /// The patches of a floor whose slots lie in one of these.
    [[nodiscard]] row_answer<std::vector<const folder_patch*>> patches_in(std::string_view surface,
                                                                          std::span<const surface_slot_rect> slots);
    /// The squares of a window that have a row on the page of their region, damaged ones too.
    [[nodiscard]] row_answer<std::vector<square_place>> present(const square_window& window, square_parts parts);
    /// The squares that a box touches, and those of everything that reaches into one of them and touches the box too.
    [[nodiscard]] row_answer<std::vector<square_place>> reached(const scene_box& box, scene_channels channels);
    /// The patches that touch a box.
    [[nodiscard]] row_answer<std::vector<const folder_patch*>> touching(const scene_box& box, scene_channels channels);
    /// The patches of every square in which the last search of a window can find one.
    [[nodiscard]] row_answer<std::vector<const folder_patch*>> searched(const scene_ground_search& window);
    /// The squares of all paint that can lie on a painted cell near a window.
    [[nodiscard]] row_answer<std::vector<square_place>> paint_beside(const scene_box& box);
    /// The patches whose records can touch one of these, with those that hold the lines of such a wall.
    [[nodiscard]] row_answer<std::vector<const folder_patch*>> around(std::span<const folder_patch* const> asked);

    /// The squares in which the patches of these slots stand.
    [[nodiscard]] square_window homes_of(const map_surface& surface, surface_slot_rect slots) const;
    /// The square in which a patch of this floor stands. Nothing for a slot outside of the world.
    [[nodiscard]] std::optional<square_place> home_of(patch_key_view key, const map_surface& surface) const;
    [[nodiscard]] std::span<const map_surface> settings_floors() const noexcept { return settings_floors_; }
    [[nodiscard]] const row_form& form() const noexcept { return form_; }
    /// The floors of map.json and those of every square that is decoded, in the ordinal order of their names.
    [[nodiscard]] std::vector<ground_surface> known_floors() const;
    [[nodiscard]] std::size_t floor_count() const noexcept;
    /// Where the same floors really stand.
    [[nodiscard]] const floor_places& places() const noexcept { return places_; }
    /// Whether a floor stands in a square with all its patches.
    [[nodiscard]] std::optional<square_place> own_square(const map_surface& surface) const noexcept;
    /// The ground of a loaded square. Nothing when it has none.
    [[nodiscard]] const square_ground* ground(square_place square);
    /// The square in which something living of this kind has the name.
    [[nodiscard]] row_answer<std::optional<square_place>> home_named(thing_kind kind, std::string_view id) const;
    /// Whether nothing living has a name, and the map keeps it for something that is gone. Somebody has looked it up.
    [[nodiscard]] bool is_kept(thing_kind kind, std::string_view id) const noexcept;
    /// Every name that was looked up, those that nobody has included.
    [[nodiscard]] std::vector<std::string_view> names() const;
    /// Remembers where a name stands.
    void add_name(std::string name, std::vector<name_home> homes);

  private:
    struct known_name {
        std::string name;
        std::vector<name_home> homes;
    };

    [[nodiscard]] const known_name* known(std::string_view name) const noexcept;
    /// Visits the squares of a window that have a row on the page of their region, and notes that somebody has looked.
    template <typename Visit>
    void each_row(const square_window& window, square_parts parts, not_loaded& missing, const Visit& visit);
    /// Adds the squares of an answer, or what it lacks.
    void add_squares(const row_answer<std::vector<square_place>>& more, std::vector<square_place>& squares,
                     not_loaded& missing);
    /// The squares of the turned floors that a window finds only because it is turned on them.
    [[nodiscard]] row_answer<std::vector<square_place>> turned_beside(const scene_box& box);
    [[nodiscard]] row_answer<const square_ground*> ground_named(thing_kind kind, std::string_view id);
    [[nodiscard]] loaded_folder_piece<square_ground> decode(const loaded_square& square);
    /// Charges the lists of one kind that an answer builds. They die before the next one, so the longest ones count.
    void list_room(std::uint64_t& longest, std::uint64_t bytes);

    const map_folder& map_;
    folder_reading& reading_;
    folder_budget& budget_;
    row_form form_;
    const square_store* store_;
    std::vector<map_surface> settings_floors_;
    std::vector<loaded_folder_piece<square_ground>> grounds_;
    floor_places places_;
    std::vector<known_name> names_;
    std::uint64_t charged_ = 0;
    std::uint64_t square_lists_ = 0;
    std::uint64_t patch_lists_ = 0;
};

/// Ends a window with a question that a map folder does not answer yet.
[[noreturn]] void not_in_this_step(std::string_view question);

} // namespace khaoz::worlddata::map
