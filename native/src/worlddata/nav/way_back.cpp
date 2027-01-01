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
    case stage::around:
        return step_around(columns);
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
    // The footprint also takes ground that is more than a step below, because a slope can lead there.
    const bool beyond = under.size() == 0 || nearest_surface(under, feet_.y) < feet_.y - ground_->body().step;
    if (sweep_.over_hole() || beyond) {
        find_choices();
    } else {
        centre_.look_around(feet_, axes_.x.size);
        stage_ = stage::around;
    }
    return taken;
}

template <class Ground> uint32_t way_back_request<Ground>::step_around(uint32_t columns) noexcept {
    const auto taken = centre_.step(columns);
    if (centre_.next() != operation::done)
        return taken;
    // The first stands lie up to a column more than a radius behind an edge. On the way there a body can be off the
    // hole, in a cell that has no stand because its middle is over the hole or too near to a wall.
    if (centre_.over_hole())
        find_choices();
    else
        finish(std::nullopt);
    return taken;
}

template <class Ground> void way_back_request<Ground>::find_choices() noexcept {
    const double reach = way_back_reach(ground_->body().radius, axes_.x.size);
    const auto [width, height] = ground_->columns().size();
    const auto x = columns_near(feet_.x, axes_.x, reach);
    const auto z = columns_near(feet_.z, axes_.z, reach);
    box_ = {x.first, std::min(x.last, width - 1), z.first, std::min(z.last, height - 1)};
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
    if (row_ < box_.z1)
        ++row_;
    else if (std::isfinite(chosen_.squared))
        picking_ = true;
    else
        finish(std::nullopt);
}

template <class Ground> uint32_t way_back_request<Ground>::choose_stand() noexcept {
    double best = std::numeric_limits<double>::infinity();
    for (int32_t sheet = 0; sheet < ground_->sheet_count(); ++sheet)
        ground_->for_open({sheet, chosen_.x + axes_.first.x, chosen_.z + axes_.first.z},
                          [&](node cell, khaoz_nav_vector feet) {
                              const double away = std::abs(static_cast<double>(feet.y) - feet_.y);
                              if (away < best || (away == best && feet.y < resting_.y)) {
                                  best = away;
                                  stand_ = cell;
                                  resting_ = feet;
                              }
                          });
    if (ground_->waits())
        return 0;
    last_ = chosen_;
    if (std::isfinite(best))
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
    floor_ = feet_.y;
    on_floor_ = false;
    crossed_stand_.reset();
    stage_ = stage::line;
}

template <class Ground> uint32_t way_back_request<Ground>::step_line() noexcept {
    const auto crossed = ground_->columns().at(at_.x, at_.z);
    if (ground_->waits())
        return 0;
    const bool there = at_.x == chosen_.x && at_.z == chosen_.z;
    if (!take_floor(crossed)) {
        begin_choice();
    } else if (!on_floor_) {
        if (there)
            begin_choice();
        else
            cross();
    } else {
        const auto stand = there ? std::optional(stand_) : stand_on_floor(crossed);
        const auto before = crossed_stand_;
        // Where the bake knows a step, its answer counts.
        const bool stepped = !before || !stand ||
                             (before->x == stand->x && before->z == stand->z
                                  ? *before == *stand
                                  : ground_->walked(*before, {stand->x - before->x, stand->z - before->z}) == stand);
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
    return 1;
}

template <class Ground> bool way_back_request<Ground>::take_floor(const column& crossed) noexcept {
    const auto& body = ground_->body();
    const auto floor = sweep_.floor_near(crossed, floor_);
    const bool first = at_.x == from_.x && at_.z == from_.z;
    // What the reach of the footprint allows beyond a step is the slope under one radius.
    const double slope = body.radius > 0.0 ? (body.surface_reach - body.step) / body.radius : 0.0;
    const double most = first ? body.step : std::max(body.step, slope * axes_.x.size * std::numbers::sqrt2);
    if (!floor || *floor < floor_ - most)
        return !on_floor_;
    if (*floor > floor_ + most)
        return false;
    // The body can only go back to ground that it touches now, and not across a gap. A column is floor by its middle,
    // so along each axis the real edge can lie half a column beyond its border.
    const auto size = static_cast<double>(axes_.x.size);
    const column_square reached{axes_.x.origin + (at_.x - 0.5) * size, axes_.z.origin + (at_.z - 0.5) * size,
                                2.0 * size};
    if (!on_floor_ && !touches({feet_, feet_}, reached, body.radius))
        return false;
    on_floor_ = true;
    floor_ = *floor;
    return true;
}

template <class Ground> void way_back_request<Ground>::cross() noexcept {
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
    // The columns have room for a body here and the bake found none, so something lies between them.
    if (centre_.has_room())
        begin_choice();
    else
        cross();
    return taken;
}

template <class Ground> khaoz_nav_vector way_back_request<Ground>::middle(direction at, double height) const noexcept {
    return {static_cast<float>(middle_of(at.x, axes_.x)), static_cast<float>(height),
            static_cast<float>(middle_of(at.z, axes_.z))};
}

template <class Ground>
std::optional<node> way_back_request<Ground>::stand_on_floor(const column& crossed) const noexcept {
    std::optional<node> found;
    for (int32_t sheet = 0; sheet < ground_->sheet_count(); ++sheet)
        ground_->for_open({sheet, at_.x + axes_.first.x, at_.z + axes_.first.z}, [&](node cell, khaoz_nav_vector feet) {
            if (!found && nearest_surface(crossed, feet.y) == floor_)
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
    if (!(squared(to, middle) <= squared(from, middle)) || !keeps_to_line(step, middle, ground.body().radius / 4.0))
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
    if (!standing.result())
        return !ground.waits() && way_back(ground, to) == place;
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
