#pragma once

#include "effective_source.hpp"
#include "search_margin.hpp"
#include "stored_ground.hpp"

namespace khaoz::worlddata::map {

struct composed_source_data;

[[nodiscard]] lattice_result<space_scope> composed_local_scope(const space_scope& scope, space_pose transform) noexcept;
/// What the reach of a search needs to know of a floor. Without a pose the scale is 1 and the farthest cell is 0.
struct searched_floor {
    double cell_metres;
    double scale;
    double farthest_cell;
    double cells = search_margin::turned_cells;
};
[[nodiscard]] exact_status local_search_rectangle(const membership_rect& world, space_pose pose,
                                                  const std::optional<space_pose>& from,
                                                  membership_rect& local) noexcept;
/// How far beside a window the search can find a patch of one floor, in metres of the world. On a floor with a pose
/// half of the longer side of the window comes on top, because the search takes the box of the turned window.
[[nodiscard]] double search_reach(const fp::FpScope& scope, const searched_floor& floor) noexcept;
/// The largest cell number of a patch.
[[nodiscard]] double farthest_cell(const surface_slot_rect& cells) noexcept;

class composed_source {
  public:
    [[nodiscard]] static lattice_result<composed_source> build(native_ground native, effective_source_input input,
                                                               std::shared_ptr<const void> owner) noexcept;

    [[nodiscard]] effective_session_result open(const space_scope& scope,
                                                const effective_session_options& options = {}) const noexcept;
    [[nodiscard]] std::string_view snapshot_id() const noexcept;
    [[nodiscard]] std::string_view root_sha256() const noexcept;
    [[nodiscard]] std::span<const effective_record_pose> record_poses() const noexcept;
    [[nodiscard]] std::span<const space_storey> storeys() const noexcept;
    [[nodiscard]] effective_patch_rows patches() const noexcept;

  private:
    explicit composed_source(std::shared_ptr<const composed_source_data> data) noexcept : data_(std::move(data)) {}
    std::shared_ptr<const composed_source_data> data_;
};

} // namespace khaoz::worlddata::map
