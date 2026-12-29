#include "membership_prism.hpp"

#include "membership_prism_piece.hpp"
#include "membership_ring_crossing.hpp"
#include "space_geometry.hpp"

#include <new>

namespace khaoz::worlddata::map {
namespace {

using enum membership_prepare_status;

const membership_prepare_failure bad{invalid, {}};
const membership_prepare_failure precision{not_representable, {}};
const membership_prepare_failure capacity{capacity_exceeded, {}};

/// The world vertices of one piece, each converted when it is asked for.
class piece_vertices {
  public:
    piece_vertices(const fp::FpScope& scope, const membership_prism_piece& piece, const resource_pose* pose) noexcept
        : scope_(scope), piece_(piece), frame_{piece.domain.frame}, pose_(pose) {}

    [[nodiscard]] bool read(std::size_t vertex, exact_xz& into) const {
        if (membership_world(frame_, piece_.address(vertex), into) != exact_status::ok)
            return false;
        if (pose_ == nullptr)
            return true;
        const auto placed = pose_->xz(scope_, into);
        const auto* world = prepared_geometry_value(placed);
        if (world != nullptr)
            into = *world;
        return world != nullptr;
    }

  private:
    const fp::FpScope& scope_;
    membership_prism_piece piece_;
    ground_frame frame_;
    const resource_pose* pose_;
};

/// The released walk of edge zero, which meets every vertex of the piece before any later edge is looked at.
std::optional<membership_prepare_failure> check_first_edge(const fp::FpScope& scope, const piece_vertices& vertices,
                                                           std::size_t count) {
    exact_xz a, b, from, to;
    if (!vertices.read(0, a) || !vertices.read(1, b) || !vertices.read(2, from))
        return precision;
    if (ring_corner_folds(scope, a, b, from))
        return bad;
    for (std::size_t next = 3; next < count; ++next) {
        if (!vertices.read(next, to))
            return precision;
        if (ring_edges_meet(scope, a, b, from, to))
            return bad;
        from = to;
    }
    return std::nullopt;
}

bool folds_at_a_corner(const fp::FpScope& scope, const piece_vertices& vertices, std::size_t count) {
    exact_xz a, b, c;
    if (!vertices.read(0, a) || !vertices.read(1, b))
        return true;
    for (std::size_t next = 2; next < count + 2; ++next) {
        if (!vertices.read(next % count, c) || ring_corner_folds(scope, a, b, c))
            return true;
        a = b;
        b = c;
    }
    return false;
}

} // namespace

std::optional<membership_prepare_failure> check_prism_domain(const fp::FpScope& scope, const water_domain& domain,
                                                             const resource_pose* pose) {
    const auto pieces = domain.rects.size() + domain.rings.size();
    if (pieces == 0)
        return bad;
    if (pieces > max_prism_pieces)
        return capacity;
    std::size_t pairs = 0;
    for (std::size_t i = 0; i < pieces; ++i) {
        const membership_prism_piece piece{domain, i};
        const auto count = piece.size();
        if (count < 3)
            return bad;
        if (count > max_prism_vertices || count > (ring_pair_budget::maximum - pairs) / count)
            return capacity;
        pairs += count * count;
        if (const auto* r = piece.rectangle(); r != nullptr && (r->min_x >= r->max_x || r->min_z >= r->max_z))
            return bad;
        const piece_vertices vertices(scope, piece, pose);
        if (auto failure = check_first_edge(scope, vertices, count))
            return failure;
        if (folds_at_a_corner(scope, vertices, count) ||
            ring_crosses_itself(scope, count,
                                [&](std::size_t vertex, exact_xz& into) { return vertices.read(vertex, into); }))
            return bad;
    }
    return std::nullopt;
}

} // namespace khaoz::worlddata::map
