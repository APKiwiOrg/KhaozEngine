#include "surface_incidence.hpp"

#include "answer_errors.hpp"
#include "map_text.hpp"
#include "refusal_error.hpp"
#include "surface_ranges.hpp"

#include <algorithm>
#include <array>
#include <numeric>
#include <span>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

exact_value difference(exact_value a, exact_value b) {
    exact_value result;
    require(a.subtract(b, result));
    return result;
}

exact_value product(exact_value a, exact_value b) {
    exact_value result;
    require(a.multiply(b, result));
    return result;
}

exact_value quotient(exact_value a, exact_value b) {
    exact_value result;
    require(a.divide_by(b, result));
    return result;
}

void widen(membership_rect& bounds, const membership_rect& other) {
    bounds.minimum.x = std::min(bounds.minimum.x, other.minimum.x);
    bounds.minimum.z = std::min(bounds.minimum.z, other.minimum.z);
    bounds.maximum.x = std::max(bounds.maximum.x, other.maximum.x);
    bounds.maximum.z = std::max(bounds.maximum.z, other.maximum.z);
}

/// A rectangle without corners, or a line of two, or a triangle.
struct shape {
    membership_rect bounds;
    std::span<const exact_xz> corners;
};

membership_rect bounds_of(std::span<const exact_xz> points) {
    membership_rect bounds{points[0], points[0]};
    for (const auto& point : points.subspan(1))
        widen(bounds, {point, point});
    return bounds;
}

exact_value cross(const exact_xz& a, const exact_xz& b, const exact_xz& p) {
    const auto first = product(difference(b.x, a.x), difference(p.z, a.z));
    return difference(first, product(difference(b.z, a.z), difference(p.x, a.x)));
}

/// The part of a line that lies between two bounds of one axis, cut from low and high.
struct line_part {
    exact_value low;
    exact_value high;

    bool cut(exact_value start, exact_value step, exact_value minimum, exact_value maximum) {
        if (step.sign() == 0)
            return start >= minimum && start <= maximum;
        auto first = quotient(difference(minimum, start), step);
        auto last = quotient(difference(maximum, start), step);
        if (first > last)
            std::swap(first, last);
        low = std::max(low, first);
        high = std::min(high, last);
        return low <= high;
    }
};

bool line_touches(const exact_xz& a, const exact_xz& b, const membership_rect& rect) {
    line_part part{};
    require(exact_value::make(1, 1, part.high));
    return part.cut(a.x, difference(b.x, a.x), rect.minimum.x, rect.maximum.x) &&
           part.cut(a.z, difference(b.z, a.z), rect.minimum.z, rect.maximum.z);
}

bool inside(const exact_xz& p, std::span<const exact_xz> corners) {
    const auto& a = corners[0];
    const auto& b = corners[1];
    const auto& c = corners[2];
    const auto ab = cross(a, b, p).sign();
    const auto bc = cross(b, c, p).sign();
    const auto ca = cross(c, a, p).sign();
    return cross(a, b, c).sign() != 0 && ((ab >= 0 && bc >= 0 && ca >= 0) || (ab <= 0 && bc <= 0 && ca <= 0));
}

bool touches(const shape& given, const membership_rect& rect) {
    if (!given.bounds.touches(rect))
        return false;
    const auto& corners = given.corners;
    if (corners.empty() || line_touches(corners[0], corners[1], rect))
        return true;
    if (corners.size() == 2)
        return false;
    if (line_touches(corners[1], corners[2], rect) || line_touches(corners[2], corners[0], rect))
        return true;
    return inside(rect.minimum, corners) || inside({rect.minimum.x, rect.maximum.z}, corners) ||
           inside({rect.maximum.x, rect.minimum.z}, corners) || inside(rect.maximum, corners);
}

class incidence {
  public:
    incidence(const resident_records& records, const incidence_limits& limits)
        : records_(records), limits_(limits), lists_(records.patches().size()), seen_(records.rows().size()) {
        bounds_.reserve(lists_.size());
        for (const auto* patch : records.patches()) {
            surface_slot_rect cells{};
            require(patch_cells(patch->data(), cells));
            membership_rect world;
            require(world_of(cells, records.frame(patch->data().key.surface_id), world));
            bounds_.push_back(world);
        }
        std::vector<std::uint32_t> order(lists_.size());
        std::iota(order.begin(), order.end(), 0U);
        nodes_.reserve(2 * order.size());
        if (!order.empty())
            root_ = build(order, true);
    }

    std::vector<std::vector<std::uint32_t>> all() && {
        const auto rows = records_.rows();
        for (std::uint32_t row = 0; row < rows.size(); ++row)
            add(row);
        for (auto& list : lists_) {
            // The anchors come in the order of their keys, only the names of one patch may not.
            std::ranges::sort(list, [&](std::uint32_t a, std::uint32_t b) {
                if (rows[a].patch != rows[b].patch)
                    return rows[a].patch < rows[b].patch;
                const auto order = ordinal_compare(rows[a].record->id, rows[b].record->id);
                return order == 0 ? a < b : order < 0;
            });
        }
        return std::move(lists_);
    }

  private:
    static constexpr auto no_node = static_cast<std::uint32_t>(-1);
    struct node {
        membership_rect bounds;
        std::uint32_t left;
        /// no_node for a leaf, whose left is the place of its patch.
        std::uint32_t right;
    };

    static constexpr std::int64_t reference_work = 8;
    static constexpr std::int64_t corner_work = 32;

    void work(std::int64_t amount) {
        work_ += amount;
        if (work_ > limits_.work)
            reject(refusal(reason::work_capacity_exceeded)
                       .budget("MaxIncidenceWork")
                       .actual_count(work_)
                       .limit(limits_.work));
    }

    std::uint32_t build(std::span<std::uint32_t> order, bool by_x) {
        const auto at = static_cast<std::uint32_t>(nodes_.size());
        if (order.size() == 1) {
            nodes_.push_back({bounds_[order[0]], order[0], no_node});
            return at;
        }
        const auto middle = order.size() / 2;
        std::ranges::nth_element(order, order.begin() + static_cast<std::ptrdiff_t>(middle), {},
                                 [&](std::uint32_t i) { return by_x ? bounds_[i].minimum.x : bounds_[i].minimum.z; });
        nodes_.push_back({});
        const auto left = build(order.first(middle), !by_x);
        const auto right = build(order.subspan(middle), !by_x);
        auto bounds = nodes_[left].bounds;
        widen(bounds, nodes_[right].bounds);
        nodes_[at] = {bounds, left, right};
        return at;
    }

    // The depth is the logarithm of the number of patches.
    void visit(std::uint32_t at, const shape& given) {
        work(1);
        const auto& here = nodes_[at];
        if (!here.bounds.touches(given.bounds))
            return;
        if (here.right != no_node) {
            visit(here.left, given);
            visit(here.right, given);
            return;
        }
        if (here.left == records_.rows()[row_].patch)
            return;
        work(corner_work * static_cast<std::int64_t>(given.corners.size()));
        if (!touches(given, here.bounds))
            return;
        auto& list = lists_[here.left];
        if (!list.empty() && list.back() == row_)
            return;
        if (++found_ > limits_.rows)
            reject(refusal(reason::work_capacity_exceeded)
                       .budget("MaxIncidentRows")
                       .actual_count(found_)
                       .limit(limits_.rows));
        list.push_back(row_);
    }

    void lines(std::span<const exact_xz> points) {
        for (std::size_t i = 1; i < points.size(); ++i) {
            const auto line = points.subspan(i - 1, 2);
            visit(root_, {bounds_of(line), line});
        }
    }

    void cells(patch_key_view lattice, std::span<const std::int32_t> slots) {
        for (const auto slot : slots) {
            const auto rect = cell_rect(records_.frame(lattice.surface_id), lattice, slot);
            if (const auto* refused = std::get_if<refusal>(&rect))
                reject(*refused);
            if (const auto* status = std::get_if<exact_status>(&rect))
                throw not_exact(*status);
            const auto& corners = *std::get_if<std::array<exact_xz, 2>>(&rect);
            visit(root_, {{corners[0], corners[1]}, {}});
        }
    }

    exact_xz world(const lattice_vertex& vertex) const {
        exact_xz result;
        require(frame_world(records_.frame(vertex.surface_id), vertex.address, result));
        return result;
    }

    std::vector<exact_xz> chain_points(const boundary_chain& chain) const {
        std::vector<exact_xz> points;
        points.reserve(chain.vertices.size());
        for (const auto& row : chain.vertices)
            points.push_back(world(row.vertex));
        return points;
    }

    void shapes(const boundary_chain& chain) { lines(chain_points(chain)); }
    void shapes(const surface_seam& seam) {
        for (const auto& edge : {seam.first, seam.second})
            lines(std::array{world(edge.from), world(edge.to)});
    }
    void shapes(const cave_portal& portal) {
        std::vector<exact_xz> points;
        points.reserve(portal.interval.size());
        for (const auto& vertex : portal.interval)
            points.push_back(world(vertex));
        lines(points);
    }
    void shapes(const space_footprint& footprint) { cells(footprint.lattice, footprint.slot_cells); }
    void shapes(const horizontal_opening& opening) { cells(opening.patch, opening.slot_cells); }
    void shapes(const wall_strip& strip) {
        const auto* lower = chain_of(strip.lower_chain);
        const auto* upper = chain_of(strip.upper_chain);
        if (lower == nullptr || upper == nullptr)
            return;
        auto bottom = chain_points(*lower);
        const auto top = chain_points(*upper);
        if (bottom.size() != top.size()) {
            // A strip whose chains do not fit touches everything around both of them.
            bottom.insert(bottom.end(), top.begin(), top.end());
            visit(root_, {bounds_of(bottom), {}});
            return;
        }
        for (std::size_t i = 1; i < bottom.size(); ++i) {
            const std::array first{bottom[i - 1], bottom[i], top[i]};
            const std::array second{bottom[i - 1], top[i], top[i - 1]};
            visit(root_, {bounds_of(first), first});
            visit(root_, {bounds_of(second), second});
        }
    }
    void shapes(const vertical_link& link) {
        for (const auto& list : {link.geometry_owners, link.openings, link.portals})
            for (const auto& reference : list) {
                work(reference_work);
                if (const auto target = records_.find(reference))
                    open(static_cast<std::uint32_t>(*target));
            }
    }
    void shapes(const space_record&) {}
    void shapes(const prism_domain&) {}

    const boundary_chain* chain_of(const record_ref& reference) const noexcept {
        const auto row = records_.find(reference);
        return row ? std::get_if<boundary_chain>(&records_.rows()[*row].record->value) : nullptr;
    }

    void open(std::uint32_t row) {
        if (std::exchange(seen_[row], row_ + 1) != row_ + 1)
            open_.push_back(row);
    }

    // C# follows a link along every path without a circle. Each record once gives the same patches.
    void add(std::uint32_t row) {
        row_ = row;
        open(row);
        while (!open_.empty()) {
            const auto next = open_.back();
            open_.pop_back();
            work(reference_work);
            std::visit([this](const auto& value) { shapes(value); }, records_.rows()[next].record->value);
        }
    }

    const resident_records& records_;
    incidence_limits limits_;
    std::vector<membership_rect> bounds_;
    std::vector<node> nodes_;
    std::uint32_t root_ = 0;
    std::vector<std::vector<std::uint32_t>> lists_;
    std::vector<std::uint32_t> seen_;
    std::vector<std::uint32_t> open_;
    std::uint32_t row_ = 0;
    std::int64_t work_ = 0;
    std::int64_t found_ = 0;
};

} // namespace

std::vector<std::vector<std::uint32_t>> incident_rows(const resident_records& records, const incidence_limits& limits) {
    return incidence(records, limits).all();
}

} // namespace khaoz::worlddata::map
