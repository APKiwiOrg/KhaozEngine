#pragma once

#include "folder_square_capture.hpp"
#include "scene_spatial_index.hpp"

#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {

/// The answers of a map folder about objects, buildings, lights, markers, water, roof links and roof groups, and about
/// everything that stands inside of them. It loads nothing.
class folder_scene_owners {
  public:
    /// All of them outlive this. The budget keeps the charge for what is decoded.
    folder_scene_owners(folder_scene_rows& ground, const folder_plant_chunks& chunks, folder_reading& reading,
                        std::shared_ptr<const map_root> root, std::shared_ptr<const verified_assets> assets,
                        std::string_view digest, folder_budget& budget)
        : ground_(ground), reading_(reading), root_(root), budget_(budget),
          capture_(ground, chunks, std::move(root), std::move(assets), digest, budget) {}
    folder_scene_owners(const folder_scene_owners&) = delete;
    folder_scene_owners& operator=(const folder_scene_owners&) = delete;
    ~folder_scene_owners() { budget_.release(charged_); }

    /// What is decoded of a loaded square. Null when nothing in it has an owner and no plant row.
    [[nodiscard]] square_owners* at(square_place square);
    /// Whether an earlier answer has named this, so that it has an owner.
    [[nodiscard]] bool has(scene_dependency_key key) const { return find(key).has_value(); }
    /// The square of whoever owns this. Nothing for what the map itself has, and for what nobody has.
    [[nodiscard]] row_answer<std::optional<square_place>> square_of(scene_dependency_key key);
    /// A row with the box of its place. Null for what the map itself has, and for what nobody has.
    [[nodiscard]] row_answer<const scene_resource*> row(scene_dependency_key key);
    /// An owner with the edges in both directions. Null when nobody has this name.
    [[nodiscard]] row_answer<const scene_owner*> owner(std::string_view id);
    [[nodiscard]] row_answer<std::vector<const scene_resource*>> touching(const scene_box& box, scene_channels channels,
                                                                          scene_row_filter filter);
    [[nodiscard]] row_answer<bool> is_global(scene_dependency_key key);
    [[nodiscard]] row_answer<std::span<const prefab_reference* const>> roofs_of(scene_dependency_key key);
    /// The paint of the map, of buildings and of objects that can lie on a painted cell near a window.
    [[nodiscard]] row_answer<std::vector<scene_painter>> painters_near(const scene_box& box);
    /// Leaves out paint that only its own lattice brings to a place, because the floor that it paints stands elsewhere.
    /// A search counts the painted cells, and a box without one counts where the paint really lies.
    [[nodiscard]] row_answer<std::vector<const folder_patch*>>
    where_they_paint(row_answer<std::vector<const folder_patch*>> found, const scene_box& box,
                     const membership_rect* search = nullptr);
    /// Which of the objects that are decoded are roofs, and what their buildings name in vain.
    [[nodiscard]] row_answer<const scene_roofs*> roofs();

  private:
    struct owned_row {
        square_owners* part;
        scene_resource* row;
    };
    using place_answer = row_answer<std::optional<scene_box>>;
    using floor_answer = row_answer<std::optional<outside_places::standing_floor>>;

    [[nodiscard]] std::optional<owned_row> find(scene_dependency_key key) const;
    /// A row that may have no box yet.
    [[nodiscard]] row_answer<std::optional<owned_row>> named(scene_dependency_key key);
    /// A row that the model of an object brings. No page has such a name.
    [[nodiscard]] row_answer<std::optional<owned_row>> named_by_model(scene_dependency_key key);
    /// The square that the pages name for a thing of this kind.
    [[nodiscard]] row_answer<std::optional<square_place>> home_of(scene_dependency_key key) const;
    /// Where a row stands. Nothing for a thing that only its links or its building bring in.
    [[nodiscard]] place_answer place_of(square_owners& part, scene_resource& row);
    [[nodiscard]] place_answer place_of_light(square_owners& part, scene_resource& row);
    /// Whether a link or a room of a building brings a roof group in, so that it needs no place.
    [[nodiscard]] row_answer<bool> is_brought(square_owners& part, const scene_resource& group);
    /// The box of a building or an object with all that it follows outside, as its row in other squares has it.
    [[nodiscard]] place_answer whole_place(square_owners& part, const scene_owner& owner);
    [[nodiscard]] place_answer measured(const square_owners& part, const scene_owner& owner);
    [[nodiscard]] floor_answer floor_named(std::string_view id);
    [[nodiscard]] row_answer<std::optional<floor_points>> chain_named(const standing_parts::outside_name& name);
    [[nodiscard]] row_answer<const effective_transform*> seat_of(std::string_view placement);
    void look_inside(const owned_row& child, const inner_work& work);
    /// A floor in the search for paint. Nothing when nobody has it, or when it is a floor of an owner without a patch.
    [[nodiscard]] row_answer<std::optional<scene_paint_floor>> paint_floor(std::string_view id);
    /// Adds the edges of an owner that lead into other squares and back, or says what they wait for.
    [[nodiscard]] not_loaded link(square_owners& part, std::string_view id, scene_owner& owner);
    void keep(std::uint64_t bytes);
    void list_room(std::uint64_t bytes);

    folder_scene_rows& ground_;
    folder_reading& reading_;
    std::shared_ptr<const map_root> root_;
    folder_budget& budget_;
    folder_square_capture capture_;
    /// Sorted by place.
    std::vector<std::unique_ptr<square_owners>> parts_;
    /// A product can hold an earlier one, so each list stays as it was given out.
    std::vector<std::unique_ptr<const scene_roofs>> roofs_;
    std::size_t roof_parts_ = 0;
    std::uint64_t charged_ = 0;
    std::uint64_t lists_ = 0;
};

} // namespace khaoz::worlddata::map
