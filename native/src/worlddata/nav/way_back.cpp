#include "way_back.hpp"
#include "footprint_geometry.hpp"
#include "map_ground.hpp"
#include "world_ground.hpp"

#include <cmath>
#include <numbers>

namespace khaoz::worlddata::nav {
namespace {

int column_at(float value, grid_axis axis) noexcept {
    return static_cast<int>(std::floor((static_cast<double>(value) - axis.origin) / axis.size));
}

double middle_of(int column, grid_axis axis) noexcept {
    return axis.origin + (column + 0.5) * static_cast<double>(axis.size);
}

/// The columns from the edge on whose middle is at most this far from a point along one axis.
column_span columns_near(float value, grid_axis axis, double reach) noexcept {
    const double from = (static_cast<double>(value) - axis.origin) / axis.size - 0.5;
    const double most = reach / axis.size;
    return {static_cast<int>(std::max(0.0, std::ceil(from - most))), static_cast<int>(std::floor(from + most))};
}

/// The height of the surface of a column that is nearest to another one. The column is not empty.
template <class Column> double nearest_surface(const Column& column, double height) noexcept {
    double nearest = column.height(0);
    for (std::size_t i = 1; i < column.size(); ++i)
        if (const double next = column.height(i); std::abs(next - height) < std::abs(nearest - height))
            nearest = next;
    return nearest;
}

template <class Request, class Ground> void run_all(Request& request, const Ground& ground) noexcept {
    while (request.next() != operation::done && !ground.waits())
        request.step(std::numeric_limits<uint32_t>::max());
}

/// What counts as no difference in height, as for a body that stands.
constexpr double level = 0.001;

/// How much nearer another place has to lie at the end of a step. It is far more than the coordinates of a large map
/// round off, and it bounds how often a body can turn to another place.
constexpr double nearer = 0.01;

double squared(khaoz_nav_vector a, khaoz_nav_vector b) noexcept {
    const double dx = static_cast<double>(a.x) - b.x;
    const double dz = static_cast<double>(a.z) - b.z;
    return dx * dx + dz * dz;
}

/// Whether a step ends at most this far beside the straight line from its start to a place.
bool keeps_to_line(khaoz_nav_segment step, khaoz_nav_vector place, double most) noexcept {
    const auto [from, to] = step;
    const double aside = (static_cast<double>(place.x) - from.x) * (static_cast<double>(to.z) - from.z) -
                         (static_cast<double>(place.z) - from.z) * (static_cast<double>(to.x) - from.x);
    return aside * aside <= most * most * squared(from, place);
}

} // namespace

template <class Ground>
way_back_request<Ground>::way_back_request(const Ground& ground, khaoz_nav_vector feet) noexcept
    : ground_(&ground), feet_(feet), sweep_(ground.columns(), {feet, feet}, ground.areas(), footprint_rule::near_edge),
      centre_(ground.columns(), {feet, feet}, ground.areas(), footprint_rule::near_edge), standing_(ground, feet) {
    // Only then do the columns count the cells.
    if (ground.empty() || !ground.one_frame())
        finish(std::nullopt);
    else
        axes_ = ground.axes({});
}

template <class Ground> operation way_back_request<Ground>::next() const noexcept {
    switch (stage_) {
    case stage::edge:
    case stage::way:
        return sweep_.next();
    case stage::choose:
        return picking_ ? operation::endpoint_layer : operation::footprint_row;
    case stage::stand:
        return standing_.next();
    case stage::line:
        return operation::cell_crossing;
    case stage::ground:
    case stage::rim:
    case stage::face:
        return operation::footprint_column;
    case stage::around:
    case stage::hidden:
        return centre_.next();
    case stage::done:
        break;
    }
    return operation::done;
}

template <class Ground> void way_back_request<Ground>::take_list() noexcept {
    sweep_.take_list();
    centre_.take_list();
    standing_.take_list();
}

template <class Ground> uint32_t way_back_request<Ground>::step(uint32_t columns) noexcept {
    switch (stage_) {
    case stage::edge:
        return step_edge(columns);
    case stage::ground:
        return step_ground(columns);
    case stage::around:
        return step_around(columns);
    case stage::rim:
        return step_rim(columns);
    case stage::choose:
        if (picking_)
            return choose_stand();
        choose_row();
        break;
    case stage::stand:
        return step_stand(columns);
    case stage::way:
        return step_way(columns);
    case stage::line:
        return step_line();
    case stage::hidden:
        return step_hidden(columns);
    case stage::face:
        return step_face(columns);
    case stage::done:
        break;
    }
    return 1;
}

template <class Ground> uint32_t way_back_request<Ground>::step_edge(uint32_t columns) noexcept {
    const auto taken = sweep_.step(columns);
    if (sweep_.next() != operation::done)
        return taken;
    if (!sweep_.accepted()) {
        finish(std::nullopt);
        return taken;
    }
    sweep_.keep_distance();
    from_ = {column_at(feet_.x, axes_.x), column_at(feet_.z, axes_.z)};
    const auto under = ground_->columns().at(from_.x, from_.z);
    const double below =
        under.size() == 0 ? std::numeric_limits<double>::infinity() : feet_.y - nearest_surface(under, feet_.y);
    // The footprint also takes ground that is more than a step below, because a slope can lead there.
    find_ground(sweep_.over_hole() || below > ground_->body().step);
    return taken;
}

template <class Ground> cell_box way_back_request<Ground>::near(khaoz_nav_vector at, double reach) const noexcept {
    const auto [width, height] = ground_->columns().size();
    const auto x = columns_near(at.x, axes_.x, reach);
    const auto z = columns_near(at.z, axes_.z, reach);
    return {x.first, std::min(x.last, width - 1), z.first, std::min(z.last, height - 1)};
}

template <class Ground> void way_back_request<Ground>::find_ground(bool near_edge) noexcept {
    near_edge_ = near_edge;
    scan_.begin(near(feet_, ground_->body().radius + axes_.x.size));
    stage_ = stage::ground;
}

template <class Ground> uint32_t way_back_request<Ground>::step_ground(uint32_t columns) noexcept {
    for (uint32_t taken = 0; taken < columns; ++taken, scan_.next()) {
        if (scan_.done())
            return taken + leave_ground();
        const auto at = scan_.at();
        if (!touched(at))
            continue;
        const auto floor = sweep_.floor_near(ground_->columns().at(at.x, at.z), feet_.y);
        if (ground_->waits())
            return taken;
        if (floor)
            take_ground(at, *floor);
    }
    return columns;
}

template <class Ground> uint32_t way_back_request<Ground>::leave_ground() noexcept {
    reads_ = 1;
    // So far above all ground something carries the body that no column shows, and no way leads down from there.
    if (carried_ && feet_.y - carrier_.height > ground_->body().step + level) {
        finish(std::nullopt);
        return reads_;
    }
    const auto floor = sweep_.floor_near(ground_->columns().at(from_.x, from_.z), feet_.y);
    const bool stands = !near_edge_ && carried_ && floor &&
                        (one_ground({from_, *floor}, carrier_) || slopes({from_, *floor}, carrier_));
    if (ground_->waits())
        return 0;
    if (stands) {
        centre_.look_around(feet_, axes_.x.size);
        stage_ = stage::around;
    } else if (carried_) {
        find_choices();
    } else {
        finish(std::nullopt);
    }
    return reads_;
}

/// Ground below the feet only carries a body where nothing lies above them, as where a slope falls off from its edge.
template <class Ground> void way_back_request<Ground>::take_ground(direction at, double floor) noexcept {
    const auto order = [&](const floor_place& place) {
        const double above = place.height - feet_.y;
        const bool carries = above >= -level && above <= ground_->body().radius;
        return std::tuple(!carries, std::abs(above), squared(feet_, middle(place.at, place.height)));
    };
    if (const floor_place here{at, floor}; !carried_ || order(here) < order(carrier_)) {
        carrier_ = here;
        carried_ = true;
    }
}

template <class Ground> bool way_back_request<Ground>::touched(direction at) const noexcept {
    // A column is floor by its middle, so along each axis the real edge can lie half a column beyond its border.
    const auto size = static_cast<double>(axes_.x.size);
    const column_square reached{axes_.x.origin + (at.x - 0.5) * size, axes_.z.origin + (at.z - 0.5) * size, 2.0 * size};
    return touches({feet_, feet_}, reached, ground_->body().radius);
}

template <class Ground> bool way_back_request<Ground>::on_level(double height) const noexcept {
    return std::abs(height - carrier_.height) < ground_->body().step - level;
}

template <class Ground> bool way_back_request<Ground>::ends_at(direction at) noexcept {
    const double size = axes_.x.size;
    const column_square square{axes_.x.origin + at.x * size, axes_.z.origin + at.z * size, size};
    if (!touches({feet_, feet_}, square, ground_->body().radius + size))
        return false;
    const auto there = ground_->columns().at(at.x, at.z);
    const auto floor = sweep_.floor_near(there, carrier_.height);
    const bool hole = centre_.over_hole() && !floor && centre_.is_hole(there);
    if (!hole && !floor)
        return false;
    if (there.size() == 0)
        return true;
    const floor_place lower{at, floor ? *floor : nearest_surface(there, carrier_.height)};
    return lower.height < carrier_.height - ground_->body().step - level && (hole || !one_ground(lower, carrier_)) &&
           !slopes(carrier_, lower);
}

template <class Ground> bool way_back_request<Ground>::one_ground(const floor_place& a, const floor_place& b) noexcept {
    return joined(a, b, true) || (!ground_->waits() && joined(a, b, false));
}

template <class Ground>
bool way_back_request<Ground>::joined(const floor_place& a, const floor_place& b, bool x_first) noexcept {
    const double step = ground_->body().step;
    auto [at, floor] = a;
    while (at.x != b.at.x || at.z != b.at.z) {
        if (at.x != b.at.x && (x_first || at.z == b.at.z))
            at.x += at.x < b.at.x ? 1 : -1;
        else
            at.z += at.z < b.at.z ? 1 : -1;
        ++reads_;
        const auto next = sweep_.floor_near(ground_->columns().at(at.x, at.z), floor);
        // A body can lie over a gap between two parts of the same level.
        if (!next)
            return std::abs(a.height - b.height) < step - level;
        if (std::abs(*next - floor) > step + level)
            return false;
        floor = *next;
    }
    return std::abs(floor - b.height) <= level;
}

// By its heights a steep slope looks like an edge. Where a wall takes the stands of two columns, those farther along or
// beside the slope still show that the bake walks nearly as high a step.
template <class Ground> bool way_back_request<Ground>::slopes(const floor_place& from, const floor_place& to) noexcept {
    const direction apart{to.at.x - from.at.x, to.at.z - from.at.z};
    const double rise = (to.height - from.height) / std::max(std::abs(apart.x), std::abs(apart.z));
    const int farthest = static_cast<int>(ground_->body().radius / axes_.x.size) + 1;
    for (const direction step :
         {direction{(apart.x > 0) - (apart.x < 0), 0}, direction{0, (apart.z > 0) - (apart.z < 0)}})
        for (int away = -farthest; away <= farthest && (step.x != 0 || step.z != 0); ++away)
            for (const direction at :
                 {direction{from.at.x + away, from.at.z}, direction{from.at.x, from.at.z + away}}) {
                ++reads_;
                const auto here = ground_->columns().at(at.x, at.z);
                const auto floor = sweep_.floor_near(here, from.height);
                const auto stand = floor ? stand_on(at, here, *floor) : std::nullopt;
                const auto next = stand ? ground_->walked(*stand, step) : std::nullopt;
                if (next && (ground_->feet(*next).y - ground_->feet(*stand).y) / rise >= 0.75)
                    return true;
            }
    return false;
}

template <class Ground> uint32_t way_back_request<Ground>::step_around(uint32_t columns) noexcept {
    const auto taken = centre_.step(columns);
    if (centre_.next() == operation::done) {
        scan_.begin(near(feet_, ground_->body().radius + 1.5 * axes_.x.size));
        stage_ = stage::rim;
    }
    return taken;
}

// The first stands lie up to a column more than a radius behind an edge. On the way there a body can be off the hole,
// in a cell that has no stand because its middle is over the hole or too near to a wall.
template <class Ground> uint32_t way_back_request<Ground>::step_rim(uint32_t columns) noexcept {
    uint32_t taken = 0;
    for (; taken < columns; scan_.next()) {
        if (scan_.done()) {
            finish(std::nullopt);
            return taken + 1;
        }
        reads_ = 1;
        const bool ends = ends_at(scan_.at());
        if (ground_->waits())
            return taken;
        taken += reads_;
        if (ends) {
            find_choices();
            return taken;
        }
    }
    return taken;
}

template <class Ground> void way_back_request<Ground>::find_choices() noexcept {
    box_ = near(feet_, way_back_reach(ground_->body().radius, axes_.x.size));
    begin_choice();
}

template <class Ground> void way_back_request<Ground>::begin_choice() noexcept {
    chosen_.squared = std::numeric_limits<double>::infinity();
    row_ = box_.z0;
    picking_ = false;
    stage_ = stage::choose;
}

template <class Ground> void way_back_request<Ground>::choose_row() noexcept {
    const double dz = middle_of(row_, axes_.z) - feet_.z;
    for (int x = box_.x0; x <= box_.x1; ++x) {
        const double dx = middle_of(x, axes_.x) - feet_.x;
        const choice here{dx * dx + dz * dz, row_, x};
        if (last_ < here && here < chosen_)
            chosen_ = here;
    }
    if (row_ < box_.z1) {
        ++row_;
    } else if (std::isfinite(chosen_.squared)) {
        picking_ = true;
    } else if (!other_level_) {
        other_level_ = true;
        last_ = {-1.0, 0, 0};
        begin_choice();
    } else {
        finish(std::nullopt);
    }
}

template <class Ground> uint32_t way_back_request<Ground>::choose_stand() noexcept {
    double best = std::numeric_limits<double>::infinity();
    for (int32_t sheet = 0; sheet < ground_->sheet_count(); ++sheet)
        ground_->for_open({sheet, chosen_.x + axes_.first.x, chosen_.z + axes_.first.z},
                          [&](node cell, khaoz_nav_vector feet) {
                              const double away = std::abs(static_cast<double>(feet.y) - carrier_.height);
                              if (away < best || (away == best && feet.y < resting_.y)) {
                                  best = away;
                                  stand_ = cell;
                                  resting_ = feet;
                              }
                          });
    if (ground_->waits())
        return 0;
    last_ = chosen_;
    if (std::isfinite(best) && on_level(resting_.y) != other_level_)
        begin_line();
    else
        begin_choice();
    return 1;
}

template <class Ground> uint32_t way_back_request<Ground>::step_stand(uint32_t columns) noexcept {
    const auto taken = standing_.step(columns);
    if (standing_.next() != operation::done)
        return taken;
    if (standing_.result() == stand_)
        stage_ = stage::way;
    else
        begin_choice();
    return taken;
}

template <class Ground> uint32_t way_back_request<Ground>::step_way(uint32_t columns) noexcept {
    const auto taken = sweep_.step(columns);
    if (sweep_.next() != operation::done)
        return taken;
    if (sweep_.accepted())
        finish(stand_);
    else
        begin_choice();
    return taken;
}

// The columns on the line cost far less than the two footprints, and rule out most stands of another level.
template <class Ground> void way_back_request<Ground>::begin_line() noexcept {
    sweep_.restart({feet_, resting_});
    at_ = from_;
    x_.start(at_.x, chosen_.x, feet_.x, resting_.x, axes_.x);
    z_.start(at_.z, chosen_.z, feet_.z, resting_.z, axes_.z);
    floor_ = carrier_.height;
    on_floor_ = over_edge_ = false;
    crossed_floor_.reset();
    crossed_stand_.reset();
    stage_ = stage::line;
}

template <class Ground> uint32_t way_back_request<Ground>::step_line() noexcept {
    const auto crossed = ground_->columns().at(at_.x, at_.z);
    if (ground_->waits())
        return 0;
    reads_ = 1;
    const bool there = at_.x == chosen_.x && at_.z == chosen_.z;
    const bool leads = take_floor(crossed);
    if (ground_->waits())
        return 0;
    if (!leads) {
        begin_choice();
    } else if (!on_floor_) {
        if (there)
            begin_choice();
        else
            cross();
    } else {
        const auto stand = there ? std::optional(stand_) : stand_on(at_, crossed, floor_);
        const auto before = crossed_stand_;
        // Where the bake knows a step, its answer counts. Elsewhere none leads higher or lower than the body climbs.
        const bool stepped =
            before && stand ? (before->x == stand->x && before->z == stand->z
                                   ? *before == *stand
                                   : ground_->walked(*before, {stand->x - before->x, stand->z - before->z}) == stand)
                            : !crossed_floor_ || std::abs(floor_ - *crossed_floor_) <= ground_->body().step + level;
        if (ground_->waits())
            return 0;
        crossed_stand_ = stand;
        if (!stepped || (there && nearest_surface(crossed, resting_.y) != floor_)) {
            begin_choice();
        } else if (there) {
            standing_.restart(resting_);
            stage_ = stage::stand;
        } else if (stand) {
            cross();
        } else {
            const auto feet = middle(at_, floor_);
            centre_.restart({feet, feet});
            stage_ = stage::hidden;
        }
    }
    return reads_;
}

template <class Ground> bool way_back_request<Ground>::take_floor(const column& crossed) noexcept {
    const auto& body = ground_->body();
    const auto floor = sweep_.floor_near(crossed, floor_);
    if (!floor)
        return !on_floor_;
    if (!on_floor_) {
        // The body can only go back to ground that it touches now, and not across a gap. What lies below the ground
        // that carries it is no ground to go to, so the line leads on over it.
        const bool lower = *floor < carrier_.height - level;
        if ((over_edge_ && lower) || !one_ground({at_, *floor}, carrier_))
            return lower;
        if (!touched(at_) || (!on_level(*floor) && *floor > feet_.y + body.step + level))
            return false;
        // A missing block can look like a gap between two parts of one ground.
        if (ground_->waits())
            return false;
    }
    on_floor_ = true;
    floor_ = *floor;
    return true;
}

template <class Ground> void way_back_request<Ground>::cross() noexcept {
    if (on_floor_)
        crossed_floor_ = floor_;
    const direction step{x_.step(z_), z_.step(x_)};
    at_ = {at_.x + step.x, at_.z + step.z};
    if (step.x != 0)
        x_.crossed(at_.x, chosen_.x);
    if (step.z != 0)
        z_.crossed(at_.z, chosen_.z);
    stage_ = stage::line;
}

template <class Ground> uint32_t way_back_request<Ground>::step_hidden(uint32_t columns) noexcept {
    const auto taken = centre_.step(columns);
    if (centre_.next() != operation::done)
        return taken;
    if (centre_.has_room()) {
        scan_.begin(near(middle(at_, floor_), ground_->body().radius + axes_.x.size / 2.0));
        stage_ = stage::face;
    } else {
        cross();
    }
    return taken;
}

// The columns have room for a body here and the bake found none, so something lies between them. A step takes the room
// too, and its columns show it. Beside an edge, low or not, the bake tells nothing.
template <class Ground> uint32_t way_back_request<Ground>::step_face(uint32_t columns) noexcept {
    uint32_t taken = 0;
    for (; taken < columns; scan_.next()) {
        if (scan_.done()) {
            if (!crossed_floor_ && floor_ < carrier_.height - level) {
                // Below the ground that carries the body it is the edge itself that hides there.
                floor_ = carrier_.height;
                on_floor_ = false;
                over_edge_ = true;
                cross();
            } else {
                begin_choice();
            }
            return taken + 1;
        }
        reads_ = 1;
        const bool face = is_face(scan_.at());
        if (ground_->waits())
            return taken;
        taken += reads_;
        if (face) {
            cross();
            return taken;
        }
    }
    return taken;
}

template <class Ground> bool way_back_request<Ground>::is_face(direction at) noexcept {
    const auto next = centre_.floor_near(ground_->columns().at(at.x, at.z), floor_);
    const double step = ground_->body().step;
    return next && (*next > floor_ + step / 2.0 || *next < floor_ - step - level) &&
           !slopes({at_, floor_}, {at, *next});
}

template <class Ground> khaoz_nav_vector way_back_request<Ground>::middle(direction at, double height) const noexcept {
    return {static_cast<float>(middle_of(at.x, axes_.x)), static_cast<float>(height),
            static_cast<float>(middle_of(at.z, axes_.z))};
}

template <class Ground>
std::optional<node> way_back_request<Ground>::stand_on(direction at, const column& there, double floor) const noexcept {
    std::optional<node> found;
    for (int32_t sheet = 0; sheet < ground_->sheet_count(); ++sheet)
        ground_->for_open({sheet, at.x + axes_.first.x, at.z + axes_.first.z}, [&](node cell, khaoz_nav_vector feet) {
            if (!found && nearest_surface(there, feet.y) == floor)
                found = cell;
        });
    return found;
}

template <class Ground> void way_back_request<Ground>::finish(std::optional<node> place) noexcept {
    place_ = place;
    stage_ = stage::done;
}

template <class Ground> std::optional<node> way_back(const Ground& ground, khaoz_nav_vector feet) noexcept {
    way_back_request request(ground, feet);
    run_all(request, ground);
    return ground.waits() ? std::nullopt : request.place();
}

template <class Ground> bool steps_back(const Ground& ground, khaoz_nav_segment step) noexcept {
    const auto [from, to] = step;
    if (admits(ground, from) || ground.waits())
        return false;
    const auto place = way_back(ground, from);
    if (!place)
        return false;
    const auto middle = ground.feet(*place);
    // Steps can join the floor below an edge to the ledge around a corner, and the straight line leads over the edge.
    const bool falls = static_cast<double>(from.y) - to.y > ground.body().step + level;
    if (falls || !(squared(to, middle) <= squared(from, middle)) ||
        !keeps_to_line(step, middle, ground.body().radius / 4.0))
        return false;
    footprint_request<typename Ground::column_source> sweep(ground.columns(), {from, from}, ground.areas(),
                                                            footprint_rule::near_edge);
    run_all(sweep, ground);
    sweep.keep_distance();
    sweep.restart(step);
    run_all(sweep, ground);
    if (ground.waits() || !sweep.accepted())
        return false;
    endpoint_request standing(ground, to);
    run_all(standing, ground);
    if (!standing.result()) {
        const auto next = way_back(ground, to);
        return next && (next == place ||
                        std::sqrt(squared(to, ground.feet(*next))) <= std::sqrt(squared(from, middle)) - nearer);
    }
    // A body can also stand on another level there, or where no way leads on to the place.
    segment_request walk(ground, {to, middle}, true);
    run_all(walk, ground);
    return standing.result() == place || walk.accepted();
}

template class way_back_request<map_ground>;
template class way_back_request<world_ground>;
template std::optional<node> way_back(const map_ground& ground, khaoz_nav_vector feet) noexcept;
template std::optional<node> way_back(const world_ground& ground, khaoz_nav_vector feet) noexcept;
template bool steps_back(const map_ground& ground, khaoz_nav_segment step) noexcept;
template bool steps_back(const world_ground& ground, khaoz_nav_segment step) noexcept;

} // namespace khaoz::worlddata::nav
