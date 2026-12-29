#pragma once

#include "prism_coverage_domain.hpp"
#include "roof_evaluation.hpp"

#include <memory>

namespace khaoz::worlddata::map::prism_coverage {

struct source_rooms {
    std::span<const topology_record* const> footprints;
    std::span<const room_domain> rooms;
    membership_rect extent;
};

struct owner_pieces {
    std::vector<std::size_t> rows;
    std::vector<bounds> boxes;
    std::optional<bounds_index> index;
    std::unique_ptr<workspace::charge> bytes;
};

void prepare_index(arithmetic& math, owner_pieces& pieces, workspace& bytes);

class partition {
  public:
    partition(const fp::FpScope& fp, const map_effective_view& view, const membership_space_index& spaces,
              workspace& bytes, roof_preparation_counts& counts, membership_face_allowance& faces,
              occupied_clip_work& clips);

    void build(const source_rooms& input);
    [[nodiscard]] std::span<const occupied_piece> pieces() const noexcept { return pieces_; }
    [[nodiscard]] owner_pieces& owner(std::size_t key) noexcept { return owners_[key]; }

  private:
    struct clipped_room {
        const room_domain& room;
        const vertical_bounds& limits;
        const vertical_bounds& parent;
        polygon_view polygon;
    };

    struct room_visit {
        std::size_t rank;
        std::size_t depth;
    };

    void build_footprints(const source_rooms& input);
    void build_room(room_visit visit, std::span<const room_domain> rooms, pair_budget& work);
    void add_room(const clipped_room& input, arithmetic& math, std::pmr::memory_resource& scratch);
    void append(std::size_t owner, polygon points, vertical_bounds vertical, std::size_t initially_reserved,
                bool canonical_floor = false);
    void share(std::size_t owner, const occupied_piece& source, vertical_bounds vertical, bool canonical_floor);
    void check_piece(std::size_t owner, polygon_view points) const;
    void publish(occupied_piece piece);

    const fp::FpScope& fp_;
    const map_effective_view& view_;
    const membership_space_index& spaces_;
    workspace& bytes_;
    occupied_clip_work& clips_;
    roof_preparation_counts& counts_;
    membership_face_allowance& face_allowance_;
    space_refinement_limits limits_;
    std::pmr::monotonic_buffer_resource storage_;
    workspace::charge retained_;
    std::vector<polygon> polygons_;
    std::vector<occupied_piece> pieces_;
    std::vector<owner_pieces> owners_;
    std::vector<std::vector<std::size_t>> rooms_by_owner_;
    std::vector<std::uint8_t> visits_;
};

} // namespace khaoz::worlddata::map::prism_coverage
