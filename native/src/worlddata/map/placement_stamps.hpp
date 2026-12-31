#pragma once

#include "../common/sha256.hpp"
#include "ground_shape.hpp"

#include <array>
#include <cstddef>
#include <optional>
#include <string_view>

namespace khaoz::worlddata::map {

class asset_graph;
struct asset_descriptor;
struct placement_render_row;

/// Tells whether two drawn things of this process are the same. Never for a file, a message or a log that is compared.
struct drawn_stamp {
    /// Every stamp starts with it. The text of a managed digest is hexadecimal and cannot.
    static constexpr std::string_view maker = "native/1";

    std::array<std::byte, 32> value{};

    friend bool operator==(const drawn_stamp&, const drawn_stamp&) = default;
};

/// A member as MapRenderTransform.ToWeldPlacement gives it to the mesh that is welded in world space.
struct weld_placement {
    float x;
    float y;
    float z;
    float scale;
    float yaw;
};

[[nodiscard]] drawn_stamp placement_row_stamp(const asset_graph& graph, const asset_descriptor& asset,
                                              const placement_render_row& row);

struct cell_stamp_head {
    submission_anchor anchor;
    float weld_cell;
    /// The digest of the routing policy, as the caller has it.
    std::string_view policy;
    std::size_t members;
};

struct cell_stamp_member {
    std::string_view id;
    std::string_view asset;
    /// The file that the merged mesh is made from.
    std::string_view tier_sha256;
    float units_to_metres;
    submission_anchor anchor;
    std::array<float, 16> matrix;
    std::optional<weld_placement> weld;
};

/// The stamp of the merged mesh of one cell. The members come in the order of their ids.
class cell_stamp_writer {
  public:
    explicit cell_stamp_writer(const cell_stamp_head& head);

    void add(const cell_stamp_member& member);
    [[nodiscard]] drawn_stamp finish() const;

  private:
    sha256_stream hash_;
};

/// The part of one roof in the merged mesh of its cell.
[[nodiscard]] drawn_stamp roof_outline_stamp(const drawn_stamp& cell, std::string_view member);

} // namespace khaoz::worlddata::map
