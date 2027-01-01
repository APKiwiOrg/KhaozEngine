#include "surface_incidence.hpp"

#include "answer_errors.hpp"
#include "map_text.hpp"
#include "membership_coordinates.hpp"
#include "refusal_error.hpp"
#include "space_effective_view.hpp"
#include "surface_ranges.hpp"

#include <algorithm>
#include <array>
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

membership_rect grown(membership_rect bounds, const exact_value& by) {
    const auto add = [&](exact_value& value) {
        const auto start = value;
        require(start.add(by, value));
    };
    bounds.minimum.x = difference(bounds.minimum.x, by);
    bounds.minimum.z = difference(bounds.minimum.z, by);
    add(bounds.maximum.x);
    add(bounds.maximum.z);
    return bounds;
}

/// The corners of a rectangle, one beside the next.
std::array<exact_xz, 4> corners_of(const membership_rect& rect) {
    return {rect.minimum, {rect.maximum.x, rect.minimum.z}, rect.maximum, {rect.minimum.x, rect.maximum.z}};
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

/// A rectangle that another place may have turned, as two triangles.
std::array<std::array<exact_xz, 3>, 2> halves_of(const std::array<exact_xz, 4>& corners) {
    return {{{corners[0], corners[1], corners[2]}, {corners[0], corners[2], corners[3]}}};
}

class incidence {
  public:
    incidence(const resident_records& records, const incidence_limits& limits, const floor_places& places)
        : records_(records), limits_(limits), places_(places), lists_(records.patches().size()),
          seen_(records.rows().size()) {
        bounds_.reserve(lists_.size());
        for (const auto* patch : records.patches()) {
            surface_slot_rect cells{};
            require(patch_cells(patch->data(), cells));
            membership_rect world;
            require(world_of(cells, records.frame(patch->data().key.surface_id), world));
            bounds_.push_back(world);
        }
        nodes_.reserve(2 * lists_.size());
        std::vector<std::uint32_t> order(lists_.size());
        for (std::uint32_t place = 0; place < places_.count(); ++place) {
            order.clear();
            for (std::uint32_t at = 0; at < lists_.size(); ++at)
                if (places_.of(records.patches()[at]->data().key.surface_id) == place)
                    order.push_back(at);
            roots_.push_back(order.empty() ? no_node : build(order, true));
        }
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

    /// Looks for the patches of the place whose metres the shape has.
    void visit(shape given) {
        if (rounded_)
            given.bounds = grown(given.bounds, places_.margin(place_));
        visit(roots_[place_], given);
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
        if (!touches(given, rounded_ ? grown(here.bounds, places_.margin(place_)) : here.bounds))
            return;
        auto& list = lists_[here.left];
        if (!list.empty() && list.back() == row_)
            return;
        if (++found_ > limits_.rows)
            reject(refusal(reason::work_capacity_exceeded)
                       .budget("MaxIncidentRows")
                       .actual_count(found_)
                       .limit(limits_.rows));
        if (limits_.before_growth && list.size() == list.capacity()) {
            const auto longer = std::max<std::size_t>(4, 2 * list.size());
            limits_.before_growth(longer * sizeof(std::uint32_t));
            list.reserve(longer);
        }
        list.push_back(row_);
    }

    void lines(std::span<const exact_xz> points) {
        for (std::size_t i = 1; i < points.size(); ++i) {
            const auto line = points.subspan(i - 1, 2);
            visit({bounds_of(line), line});
        }
    }

    membership_rect rect_of(patch_key_view lattice, const cell_block& block) const {
        const auto cell = [&](std::int32_t slot) -> membership_rect {
            const auto rect = cell_rect(records_.frame(lattice.surface_id), lattice, slot);
            if (const auto* refused = std::get_if<refusal>(&rect))
                reject(*refused);
            if (const auto* status = std::get_if<exact_status>(&rect))
                throw not_exact(*status);
            const auto& corners = *std::get_if<std::array<exact_xz, 2>>(&rect);
            return {corners[0], corners[1]};
        };
        auto bounds = cell(block.first);
        if (block.last != block.first)
            widen(bounds, cell(block.last));
        return bounds;
    }

    /// Looks for the patches under a rectangle of another place.
    void visit_moved(const membership_rect& rect, std::uint32_t own) {
        auto moved = corners_of(rect);
        for (auto& corner : moved)
            corner = places_.point(corner, {own, place_});
        rounded_ = true;
        for (const auto& half : halves_of(moved))
            visit({bounds_of(half), half});
    }

    void cells(patch_key_view lattice, std::span<const std::int32_t> slots) {
        const auto own = places_.of(lattice.surface_id);
        each_block(lattice, slots, [&](const cell_block& block) {
            const auto rect = rect_of(lattice, block);
            if (own == place_) {
                visit({rect, {}});
                return;
            }
            try {
                visit_moved(rect, own);
            } catch (const not_exact&) {
                // In the metres of a small floor a large rectangle can overflow where its cells do not.
                if (block.first == block.last)
                    throw;
                constexpr std::int32_t side = slot_cells_per_side;
                for (auto row = block.first; row <= block.last; row += side)
                    for (auto slot = row; slot <= row + (block.last - block.first) % side; ++slot)
                        visit_moved(rect_of(lattice, {slot, slot}), own);
            }
        });
    }

    /// A vertex in the metres of the place that is looked at. Out of another place it is rounded.
    exact_xz point(const lattice_vertex& vertex) {
        exact_xz result;
        require(frame_world(records_.frame(vertex.surface_id), vertex.address, result));
        const auto own = places_.of(vertex.surface_id);
        if (own == place_)
            return result;
        rounded_ = true;
        return places_.point(result, {own, place_});
    }

    std::vector<exact_xz> chain_points(const boundary_chain& chain) {
        std::vector<exact_xz> points;
        points.reserve(chain.vertices.size());
        for (const auto& row : chain.vertices)
            points.push_back(point(row.vertex));
        return points;
    }

    void shapes(const boundary_chain& chain) { lines(chain_points(chain)); }
    void shapes(const surface_seam& seam) {
        for (const auto& edge : {seam.first, seam.second})
            lines(std::array{point(edge.from), point(edge.to)});
    }
    void shapes(const cave_portal& portal) {
        std::vector<exact_xz> points;
        points.reserve(portal.interval.size());
        for (const auto& vertex : portal.interval)
            points.push_back(point(vertex));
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
            visit({bounds_of(bottom), {}});
            return;
        }
        for (std::size_t i = 1; i < bottom.size(); ++i) {
            const std::array first{bottom[i - 1], bottom[i], top[i]};
            const std::array second{bottom[i - 1], top[i], top[i - 1]};
            visit({bounds_of(first), first});
            visit({bounds_of(second), second});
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
            for (place_ = 0; place_ < roots_.size(); ++place_) {
                if (roots_[place_] == no_node)
                    continue;
                rounded_ = false;
                std::visit([this](const auto& value) { shapes(value); }, records_.rows()[next].record->value);
            }
        }
    }

    const resident_records& records_;
    incidence_limits limits_;
    const floor_places& places_;
    /// The ground of each patch in the metres of its own place.
    std::vector<membership_rect> bounds_;
    std::vector<node> nodes_;
    /// One tree for each place, or no_node where no patch stands.
    std::vector<std::uint32_t> roots_;
    std::uint32_t place_ = 0;
    /// Whether a point of the record came out of another place.
    bool rounded_ = false;
    std::vector<std::vector<std::uint32_t>> lists_;
    std::vector<std::uint32_t> seen_;
    std::vector<std::uint32_t> open_;
    std::uint32_t row_ = 0;
    std::int64_t work_ = 0;
    std::int64_t found_ = 0;
};

} // namespace

std::vector<std::vector<std::uint32_t>> incident_rows(const resident_records& records, const incidence_limits& limits,
                                                      const floor_places& places) {
    return incidence(records, limits, places).all();
}

bool window_meets(const space_scope& scope, std::uint32_t place, const surface_patch& patch, const ground_frame& frame,
                  const floor_places& places) {
    membership_rect window{};
    surface_slot_rect cells{};
    require(scope_rectangle(scope, window));
    require(patch_cells(patch.data(), cells));
    const auto own = places.of(patch.data().key.surface_id);
    if (own == place) {
        surface_slot_rect searched{};
        require(window_cells(window, frame, searched));
        return cells.overlaps(searched);
    }
    membership_rect ground{};
    exact_value cell, edge;
    require(world_of(cells, frame, ground));
    require(
        exact_value::make(frame.lattice.cell_unit_metres.numerator, frame.lattice.cell_unit_metres.denominator, cell));
    require(places.length(cell, {own, place}).add(places.margin(place), edge));
    window = grown(window, edge);
    auto corners = corners_of(ground);
    for (auto& corner : corners)
        corner = places.point(corner, {own, place});
    return std::ranges::any_of(halves_of(corners),
                               [&](const auto& half) { return touches({bounds_of(half), half}, window); });
}

} // namespace khaoz::worlddata::map
