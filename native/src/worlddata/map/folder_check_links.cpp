#include "folder_check_links.hpp"

#include "answer_errors.hpp"
#include "canonical_text.hpp"
#include "folder_homes.hpp"
#include "scene_generation.hpp"
#include "surface_patch.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <string>
#include <utility>

namespace khaoz::worlddata::map::check {
namespace {

/// The kinds of names on a page, by what a check calls them.
constexpr std::array<std::pair<thing_kind, check_kind>, 11> page_kinds{
    {{thing_kind::placement, check_kind::placement},
     {thing_kind::instance, check_kind::instance},
     {thing_kind::light, check_kind::light},
     {thing_kind::marker, check_kind::marker},
     {thing_kind::roof_link, check_kind::roof_link},
     {thing_kind::roof_group, check_kind::roof_group},
     {thing_kind::storey, check_kind::storey},
     {thing_kind::surface, check_kind::surface},
     {thing_kind::record, check_kind::record},
     {thing_kind::water, check_kind::water},
     {thing_kind::medium, check_kind::medium}}};

check_kind kind_of(thing_kind kind) {
    const auto found = std::ranges::find(page_kinds, kind, &std::pair<thing_kind, check_kind>::first);
    return found == page_kinds.end() ? check_kind::settings : found->second;
}

bool before(square_place a, square_place b) { return place_order(a, b) < 0; }

/// What a page has to say about an area.
struct page_area {
    /// Both corners belong to it, and only squares of the world count. The first one can lie behind the last one.
    square_place first;
    square_place last;
    /// In whole centimetres, rounded outward: the lower and the upper corner.
    std::array<std::int64_t, 4> box;

    [[nodiscard]] bool has(square_place square) const noexcept {
        return square.x >= first.x && square.x <= last.x && square.z >= first.z && square.z <= last.z;
    }
    [[nodiscard]] std::uint64_t squares() const noexcept {
        const auto side = [](std::int32_t low, std::int32_t high) {
            return low > high ? 0 : static_cast<std::uint64_t>(high - low) + 1;
        };
        return side(first.x, last.x) * side(first.z, last.z);
    }
};

template <typename Number> std::int32_t inside_world(Number square) {
    return static_cast<std::int32_t>(std::clamp(square, Number{-32769}, Number{32768}));
}
square_place first_square(std::int32_t x, std::int32_t z) { return {std::max(x, -32768), std::max(z, -32768)}; }
square_place last_square(std::int32_t x, std::int32_t z) { return {std::min(x, 32767), std::min(z, 32767)}; }

/// The whole centimetres below a length. The product alone could round up to them.
std::int64_t centimetres_below(double metres) {
    const double product = metres * 100, lost = std::fma(metres, 100, -product), whole = std::floor(product);
    return static_cast<std::int64_t>(whole) - (whole == product && lost < 0 ? 1 : 0);
}
std::int64_t centimetres_below(const exact_value& metres) {
    exact_value hundred, all;
    require(exact_value::make(100, 1, hundred));
    require(metres.multiply(hundred, all));
    return all.floor();
}

/// A widened box ends on both sides where it says.
page_area page_area_of(const scene_box& box) {
    const auto square = [](double metres) { return inside_world(std::floor(metres / square_metres)); };
    return {first_square(square(box.min_x), square(box.min_z)),
            last_square(square(box.max_x), square(box.max_z)),
            {centimetres_below(box.min_x), centimetres_below(box.min_z), -centimetres_below(-box.max_x),
             -centimetres_below(-box.max_z)}};
}

/// An exact area ends before its upper border.
page_area page_area_of(const exact_area& area) {
    const auto ends = [](const exact_value& low, const exact_value& high) {
        exact_value from, to;
        require(low.divide_by_positive(square_metres, from));
        require(high.divide_by_positive(square_metres, to));
        return std::pair(inside_world(from.floor()), inside_world(to.ceiling() - 1));
    };
    const auto above = [](const exact_value& metres) {
        exact_value below;
        require(metres.negate(below));
        return -centimetres_below(below);
    };
    const auto x = ends(area.lower.x, area.upper.x), z = ends(area.lower.z, area.upper.z);
    return {
        first_square(x.first, z.first),
        last_square(x.second, z.second),
        {centimetres_below(area.lower.x), centimetres_below(area.lower.z), above(area.upper.x), above(area.upper.z)}};
}

/// The same box with every square that touches it, from its centimetres alone.
page_area with_borders(const page_area& area) {
    const auto square = [](std::int64_t centimetres) {
        constexpr std::int64_t side = 6400;
        return inside_world((centimetres - ((centimetres % side) + side) % side) / side);
    };
    const auto& [min_x, min_z, max_x, max_z] = area.box;
    return {first_square(square(min_x - 1), square(min_z - 1)), last_square(square(max_x), square(max_z)), area.box};
}

/// The gap as the converter says it.
check_failure failure_of(link_gap gap) {
    check_failure result{};
    result.kind = name_of(gap.row);
    result.name = gap.holder ? std::string_view(std::string(name_of(*gap.holder)).append(" ").append(gap.holder_name))
                             : std::string_view("nothing");
    result.square = gap.square;
    if (gap.target)
        result.target = check_target{name_of(*gap.target), std::string_view(gap.target_name)};
    result.gap = std::move(gap);
    return result;
}
check_failure failure_of(link_name thing, row_fault fault) {
    return failure_of({thing.kind, fault, thing.kind, std::string(thing.id), std::nullopt, {}, {}, {}});
}

} // namespace

std::string_view folder_places::text(std::string_view value) {
    auto* const bytes = std::pmr::polymorphic_allocator<char>(&texts_).allocate(value.size() + 1);
    std::ranges::copy(value, bytes);
    return {bytes, value.size()};
}

void folder_places::add_settings(const folder_settings& settings) {
    const auto add = [&](check_kind kind, std::string_view id) {
        const link_name row{kind, text(id)};
        homes_.push_back({row, {}, row});
        return row;
    };
    const auto& members = settings.members();
    for (const auto row : settings.surfaces())
        add(check_kind::surface, canonical_decoded(canonical_object(row).at("id")));
    if (const auto water = members.find("water"))
        for (const auto medium : canonical_items(canonical_object(*water).at("media")))
            add(check_kind::medium, canonical_decoded(canonical_object(medium).at("key")));
    if (const auto foliage = members.find("foliage"))
        for (const auto row : canonical_items(canonical_object(*foliage).at("layers"))) {
            const canonical_object object(row);
            const auto layer = add(check_kind::plant_layer, canonical_decoded(object.at("id")));
            for (const auto owner : canonical_items(object.find("ownerSupports").value_or("[]")))
                homes_.push_back({{check_kind::plant_owner,
                                   text(name_of_row(thing_list::plant_owner, canonical_object(owner), layer.id))},
                                  {},
                                  layer});
        }
}

void folder_places::add_row(thing_list list, std::string_view row, square_place square, std::string_view layer) {
    squares_.insert(square);
    if (const auto kind = kind_of_list(list))
        homes_.push_back({{*kind, text(name_of_row(list, canonical_object(row), layer))}, square});
}

void folder_places::add_patch(const surface_patch& patch, square_place square) {
    squares_.insert(square);
    const auto& data = patch.data();
    const auto own = text(scene_patch_id(data.key));
    homes_.push_back({{check_kind::patch, own}, square, {}, own});
    used_.push_back({{check_kind::surface, text(data.key.surface_id)}, square});
    for (const auto& record : data.records)
        homes_.push_back({{check_kind::record, text(record.id)}, square, {}, own});
}

void folder_places::add_chunk(std::string_view layer, square_place square) {
    used_.push_back({{check_kind::plant_layer, text(layer)}, square});
}

void folder_places::add_brought(const home_row& name) {
    brought_.try_emplace({kind_of(name.entry.kind), text(canonical_decoded(name.entry.id))},
                         text(canonical_decoded(name.object)));
}
void folder_places::add_model(link_name model) { models_.insert({model.kind, text(model.id)}); }
void folder_places::add_entry(square_place square) { entries_.insert(square); }

void folder_places::add_reach(const reach_page& page) {
    const auto name = [&](thing_kind kind, std::string_view id) {
        return link_name{kind_of(kind), text(canonical_decoded(id))};
    };
    for (const auto& row : page.things) {
        reached entry{name(row.kind, row.id), row.square, row.owner, {}, row.box, row.turned};
        if (row.anchor != "null") {
            std::array<std::string_view, 3> slot{};
            static_cast<void>(canonical_cells(row.anchor, slot));
            const auto patch_on = [&](std::string_view floor) {
                return text(scene_patch_id({floor, canonical_int64(canonical_inside(slot[1])).value_or(0),
                                            canonical_int64(canonical_inside(slot[2])).value_or(0)}));
            };
            entry.patch = patch_on(canonical_decoded(slot[0]));
            // A patch has the name of its floor, so its own name comes from there and not from the anchor.
            if (row.patch)
                entry.thing = {check_kind::patch, patch_on(entry.thing.id)};
        }
        reached_.push_back(entry);
    }
    for (const auto& row : page.names)
        names_.push_back({row.square, row.owner, name(row.kind, row.id), {}});
    for (const auto& row : page.backs)
        backs_.push_back({row.square, row.source_square, name(row.target_kind, row.target_id),
                          name(row.source_kind, row.source_id)});
    for (const auto& row : page.plants)
        plants_.push_back({row.layer, name(row.kind, row.id),
                           row.mask_id ? std::optional(text(canonical_decoded(*row.mask_id))) : std::nullopt,
                           row.square, row.home, row.bounds});
}

void folder_places::sort() {
    std::ranges::sort(homes_, [](const stand& a, const stand& b) { return link_order(a.thing, b.thing) < 0; });
    std::ranges::sort(used_, [](const used_square& a, const used_square& b) {
        const auto order = link_order(a.by, b.by);
        return order != 0 ? order < 0 : before(a.square, b.square);
    });
    const auto again = std::ranges::unique(used_);
    used_.erase(again.begin(), again.end());
    std::ranges::sort(reached_, [](const reached& a, const reached& b) {
        const auto order = link_order(a.thing, b.thing);
        return order != 0 ? order < 0 : before(a.square, b.square);
    });
}

const folder_places::stand* folder_places::find(link_name thing) const {
    const auto found = std::ranges::lower_bound(
        homes_, thing, [](link_name a, link_name b) { return link_order(a, b) < 0; }, &stand::thing);
    return found != homes_.end() && found->thing == thing ? &*found : nullptr;
}

std::optional<check_failure> folder_places::compare_things(const map_links& links, check_report& report) const {
    constexpr std::array things{check_kind::medium,  check_kind::placement, check_kind::instance,   check_kind::light,
                                check_kind::marker,  check_kind::roof_link, check_kind::roof_group, check_kind::storey,
                                check_kind::surface, check_kind::water,     check_kind::patch,      check_kind::record};
    std::optional<check_failure> first;
    const auto differs = [&](link_name thing, row_fault fault) {
        ++report.kinds[static_cast<std::size_t>(thing.kind)].different;
        if (!first)
            first = failure_of(thing, fault);
    };
    for (const auto& [thing, row] : links.homes)
        if (thing == row && find(row) == nullptr)
            differs(row, row_fault::lost_thing);
    for (const auto& row : homes_)
        if (std::ranges::find(things, row.thing.kind) != things.end() && !links.homes.contains(row.thing))
            differs(row.thing, row_fault::new_thing);
    return first;
}

std::optional<check_failure> folder_places::compare_brought(const map_links& links, check_report& report) const {
    std::optional<check_failure> first;
    const auto differs = [&](row_fault fault, link_name thing, std::string_view object) {
        ++report.kinds[static_cast<std::size_t>(thing.kind)].different;
        if (!first)
            first = failure_of({thing.kind,
                                fault,
                                thing.kind,
                                std::string(thing.id),
                                check_kind::placement,
                                std::string(object),
                                {},
                                {}});
    };
    for (const auto& [thing, home] : links.homes) {
        if (thing == home || home.kind != check_kind::placement)
            continue;
        const auto found = brought_.find(thing);
        if (found == brought_.end() || found->second != home.id)
            differs(row_fault::lost_thing, thing, home.id);
    }
    for (const auto& [thing, object] : brought_)
        if (!links.homes.contains(thing))
            differs(row_fault::new_thing, thing, object);
    return first;
}

std::optional<check_failure> folder_places::compare_models(const map_links& links, check_report& report) const {
    std::optional<check_failure> first;
    const auto differs = [&](row_fault fault, link_name model) {
        ++report.kinds[static_cast<std::size_t>(model.kind)].different;
        if (!first)
            first = failure_of(model, fault);
    };
    for (const auto& model : links.models)
        if (models_.contains(model))
            ++report.kinds[static_cast<std::size_t>(model.kind)].equal;
        else
            differs(row_fault::missing, model);
    for (const auto& model : models_)
        if (!links.models.contains(model))
            differs(row_fault::spare, model);
    return first;
}

/// The rows of the other pages count as they are, because they are compared by themselves.
std::optional<check_failure> folder_places::compare_entries(check_report& report) const {
    auto asked = squares_;
    for (const auto& use : used_)
        asked.insert(use.square);
    const auto reaches = [&](const auto& rows) {
        for (const auto& row : rows)
            asked.insert(row.square);
    };
    reaches(reached_);
    reaches(names_);
    reaches(backs_);
    reaches(plants_);
    auto& count = report.kinds[static_cast<std::size_t>(check_kind::region)];
    std::optional<check_failure> first;
    const auto differs = [&](row_fault fault, square_place square) {
        ++count.different;
        if (!first)
            first = failure_of({check_kind::region, fault, {}, {}, std::nullopt, {}, square, square});
    };
    for (const auto square : asked)
        if (entries_.contains(square))
            ++count.equal;
        else
            differs(row_fault::missing, square);
    for (const auto square : entries_)
        if (!asked.contains(square))
            differs(row_fault::spare, square);
    return first;
}

bool folder_places::stands_in(link_name row, square_place square) const {
    const auto* place = find(row);
    if (place == nullptr)
        return false;
    if (!place->used_with)
        return place->square == square;
    return std::ranges::binary_search(used_, used_square{*place->used_with, square},
                                      [](const used_square& a, const used_square& b) {
                                          const auto order = link_order(a.by, b.by);
                                          return order != 0 ? order < 0 : before(a.square, b.square);
                                      });
}

bool folder_places::expect(const map_link& link, name_list& names, name_ways& ways) const {
    const auto* row = find(link.row);
    if (row == nullptr)
        return false;
    if (!link.home) {
        ++ways.nowhere;
        return true;
    }
    const auto* home = find(*link.home);
    if (home == nullptr)
        return false;
    if (home->used_with) {
        ++ways.in_settings;
        return true;
    }
    bool far = false;
    const auto one = [&](square_place square) {
        if (square == home->square)
            return;
        far = true;
        if (!link.led)
            names.push_back({square, home->square, link.target, {}});
    };
    if (row->used_with)
        for (const auto& use : std::ranges::equal_range(used_, *row->used_with, link_name_less{}, &used_square::by))
            one(use.square);
    else
        one(row->square);
    ++(!far ? ways.in_the_square : link.led ? ways.by_anchor : ways.by_row);
    return true;
}

bool folder_places::expect_back(const map_links& links, const link_back& back, name_list& backs) const {
    const auto square_of = [&](link_name thing) -> const stand* {
        const auto home = links.homes.find(thing);
        return home == links.homes.end() ? nullptr : find(home->second);
    };
    const auto *source = square_of(back.source), *target = square_of(back.target);
    if (source == nullptr || target == nullptr)
        return false;
    if (source->square != target->square)
        backs.push_back({target->square, source->square, back.target, back.source});
    return true;
}

std::optional<check_failure> folder_places::compare_names(check_kind kind, name_list& expected, name_list& found,
                                                          const map_links& links, check_report& report) const {
    const auto order = [](const page_name& a, const page_name& b) {
        if (a.square != b.square)
            return before(a.square, b.square);
        if (const auto target = link_order(a.target, b.target); target != 0)
            return target < 0;
        if (const auto source = link_order(a.source, b.source); source != 0)
            return source < 0;
        return before(a.home, b.home);
    };
    std::ranges::sort(expected, order);
    const auto again = std::ranges::unique(expected);
    expected.erase(again.begin(), again.end());
    std::ranges::sort(found, order);

    auto& count = report.kinds[static_cast<std::size_t>(kind)];
    std::optional<check_failure> first;
    auto a = expected.begin();
    auto b = found.begin();
    while (a != expected.end() || b != found.end()) {
        if (a != expected.end() && b != found.end() && *a == *b) {
            ++count.equal;
            ++a;
            ++b;
            continue;
        }
        ++count.different;
        const bool lost = b == found.end() || (a != expected.end() && order(*a, *b));
        const auto& row = lost ? *a++ : *b++;
        if (first)
            continue;
        link_gap gap{kind,
                     lost ? row_fault::missing : row_fault::spare,
                     {},
                     {},
                     row.target.kind,
                     std::string(row.target.id),
                     row.square,
                     row.home};
        const auto held_by = [&](link_name holder) {
            gap.holder = holder.kind;
            gap.holder_name = holder.id;
        };
        if (kind == check_kind::back_link)
            held_by(row.source);
        else if (lost)
            for (const auto& link : links.links)
                if (link.target == row.target && !link.led && stands_in(link.row, row.square))
                    held_by(link.holder);
        first = failure_of(std::move(gap));
    }
    return first;
}

std::optional<check_failure> folder_places::compare_boxes(const map_links& links, check_report& report) const {
    constexpr std::array with_row{check_kind::placement, check_kind::instance, check_kind::light,
                                  check_kind::water,     check_kind::patch,    check_kind::record};
    auto& count = report.kinds[static_cast<std::size_t>(check_kind::box)];
    std::optional<check_failure> first;
    const auto differs = [&](row_fault fault, link_name thing, square_place square, square_place home) {
        ++count.different;
        if (!first)
            first =
                failure_of({check_kind::box, fault, thing.kind, std::string(thing.id), std::nullopt, {}, square, home});
    };
    // A page has one box for a thing with all its parts. Only a thing without parts has an exact one.
    std::pmr::map<link_name, scene_box, link_name_less> whole(reached_.get_allocator());
    std::pmr::map<link_name, page_area, link_name_less> areas(reached_.get_allocator());
    std::pmr::set<link_name, link_name_less> turned(reached_.get_allocator());
    for (const auto& [thing, area, borders, marked] : links.boxes) {
        if (marked)
            turned.insert(thing);
        if (std::ranges::find(with_row, thing.kind) == with_row.end() || find(thing) == nullptr)
            continue;
        if (const auto* exact = std::get_if<exact_area>(&area))
            areas.emplace(thing, page_area_of(*exact));
        else if (const auto [known, added] = whole.try_emplace(thing, std::get<scene_box>(area)); !added)
            known->second = scene_union(known->second, std::get<scene_box>(area));
    }
    for (const auto& [thing, box] : whole)
        areas.emplace(thing, page_area_of(box));
    for (const auto& box : links.boxes)
        if (const auto found = areas.find(box.row); box.borders && found != areas.end())
            found->second = with_borders(found->second);

    std::pmr::vector<reached> right(reached_.get_allocator());
    for (const auto& row : reached_) {
        const auto* stands = find(row.thing);
        const auto area = areas.find(row.thing);
        const bool twice = !right.empty() && right.back().thing == row.thing && right.back().square == row.square;
        if (stands == nullptr || area == areas.end() || twice || row.home != stands->square ||
            (row.square == stands->square && !turned.contains(row.thing)) || row.patch != stands->patch ||
            row.turned != turned.contains(row.thing) || !area->second.has(row.square)) {
            differs(row_fault::spare, row.thing, row.square, row.home);
            continue;
        }
        right.push_back(row);
        if (row.box == area->second.box)
            ++count.equal;
        else
            differs(row_fault::other_box, row.thing, row.square, row.home);
    }
    for (const auto& [thing, area] : areas) {
        const auto home = find(thing)->square;
        const bool at_home = turned.contains(thing);
        const auto rows = std::ranges::equal_range(right, thing, link_name_less{}, &reached::thing);
        const auto asked = area.squares() - (area.has(home) && !at_home ? 1 : 0);
        if (rows.size() == asked)
            continue;
        // The rows are in the order of their squares, so the first gap among them is the first one that is missing.
        auto next = rows.begin();
        auto square = area.first;
        while ((square == home && !at_home) || (next != rows.end() && next->square == square)) {
            next += square == home && !at_home ? 0 : 1;
            square = square.x == area.last.x ? square_place{area.first.x, square.z + 1}
                                             : square_place{square.x + 1, square.z};
        }
        differs(row_fault::missing, thing, square, home);
        count.different += asked - rows.size() - 1;
    }
    return first;
}

std::optional<check_failure> folder_places::compare_paint(const map_links& links, check_report& report) const {
    auto& count = report.kinds[static_cast<std::size_t>(check_kind::surface)];
    std::optional<check_failure> first;
    for (const auto& [paint, floor, spans] : links.paints) {
        const auto home = links.homes.find(floor);
        const auto *own = find(paint), *under = home == links.homes.end() ? nullptr : find(home->second);
        // Whoever compares the things and the names finds these.
        if (own == nullptr || under == nullptr)
            continue;
        bool together = under->used_with ? own->used_with || spans : !own->used_with && own->square == under->square;
        if (!own->used_with)
            for (const auto& patch : std::ranges::equal_range(used_, paint, link_name_less{}, &used_square::by))
                together = together && patch.square == own->square;
        if (together) {
            ++count.equal;
            continue;
        }
        ++count.different;
        if (!first)
            first = failure_of({check_kind::surface,
                                row_fault::other_square,
                                paint.kind,
                                std::string(paint.id),
                                floor.kind,
                                std::string(floor.id),
                                own->square,
                                under->square});
    }
    return first;
}

std::optional<check_failure> folder_places::compare_plants(const map_links& links, check_report& report) {
    const auto order = [](const cleared& a, const cleared& b) {
        if (a.layer != b.layer)
            return a.layer < b.layer;
        if (const auto owner = link_order(a.owner, b.owner); owner != 0)
            return owner < 0;
        if (a.mask != b.mask)
            return a.mask < b.mask;
        return before(a.square, b.square);
    };
    std::pmr::vector<cleared> expected(plants_.get_allocator());
    std::optional<check_failure> first;
    auto& count = report.kinds[static_cast<std::size_t>(check_kind::plant_reach)];
    // More squares than there are rows always leave one without its row, and the rectangle of an owner has no limit.
    const auto enough = plants_.size() + 1;
    const auto differs = [&](row_fault fault, const cleared& row) {
        ++count.different;
        if (!first)
            first = failure_of({check_kind::plant_reach, fault, row.owner.kind, std::string(row.owner.id), std::nullopt,
                                std::string(row.mask.value_or("")), row.square, row.home});
    };
    for (const auto& plants : links.plants) {
        const auto home = links.homes.find(plants.owner);
        const auto* stands = home == links.homes.end() ? nullptr : find(home->second);
        if (stands == nullptr) {
            differs(row_fault::lost_thing, {plants.layer, plants.owner, {}, {}, {}, plants.bounds});
            continue;
        }
        const auto square = plants.mask ? plants.mask->home : stands->square;
        const auto mask = plants.mask ? std::optional(plants.mask->id) : std::nullopt;
        // Both ends of the rectangle count, as in a widened box.
        const auto& bounds = plants.bounds;
        const auto area = page_area_of(scene_box{bounds.min_x, 0, bounds.min_z, bounds.max_x, 0, bounds.max_z});
        for (auto z = area.first.z; z <= area.last.z && expected.size() < enough; ++z)
            for (auto x = area.first.x; x <= area.last.x && expected.size() < enough; ++x)
                if (square_place{x, z} != square)
                    expected.push_back({plants.layer, plants.owner, mask, {x, z}, square, bounds});
    }
    std::ranges::sort(expected, order);
    std::ranges::sort(plants_, order);
    const auto same = [](const cleared& a, const cleared& b) {
        const auto edges = [](const foliage_bounds& box) {
            return std::array{box.min_x, box.min_z, box.max_x, box.max_z};
        };
        return a.home == b.home && std::ranges::equal(edges(a.bounds), edges(b.bounds));
    };
    auto a = expected.begin(), b = plants_.begin();
    while (a != expected.end() || b != plants_.end()) {
        if (b == plants_.end() || (a != expected.end() && order(*a, *b))) {
            differs(row_fault::missing, *a++);
        } else if (a == expected.end() || order(*b, *a)) {
            // Its square may be one that nobody asked for any more.
            if (expected.size() < enough)
                differs(row_fault::spare, *b);
            ++b;
        } else {
            if (same(*a, *b))
                ++count.equal;
            else
                differs(row_fault::other_box, *b);
            ++a;
            ++b;
        }
    }
    return first;
}

std::optional<check_failure> folder_places::compare(const map_links& links, check_report& report) {
    sort();
    report.names = links.followed;
    name_list names(names_.get_allocator()), backs(names_.get_allocator());
    auto first = compare_things(links, report);
    // A row without a place on a page holds names that nobody can follow, also when it is no thing of its own.
    const auto lost = [&](check_kind kind, link_name row) {
        ++report.kinds[static_cast<std::size_t>(kind)].different;
        if (!first)
            first = failure_of(row, row_fault::lost_thing);
    };
    for (const auto& link : links.links) {
        ++report.links[static_cast<std::size_t>(link.target.kind)];
        if (!expect(link, names, report.ways))
            lost(check_kind::link, link.row);
    }
    for (const auto& back : links.backs)
        if (!expect_back(links, back, backs))
            lost(check_kind::back_link, back.source);
    if (!first && links.unknown) {
        first = check_failure{false, "name", links.unknown->kind, {}, {}, {}, {}, {}, {}, {}};
        first->target = links.unknown;
    }
    for (auto next : {compare_brought(links, report), compare_names(check_kind::link, names, names_, links, report),
                      compare_names(check_kind::back_link, backs, backs_, links, report), compare_boxes(links, report),
                      compare_plants(links, report), compare_models(links, report), compare_entries(report),
                      compare_paint(links, report)})
        if (!first)
            first = std::move(next);
    // Every name that a row gave comes out on one of the ways, and a name that leads nowhere is known as such.
    auto nowhere = links.resting.transforms_without_owner + links.resting.transfers_without_building +
                   links.resting.roofs_without_object;
    for (const auto& kind : links.missing.kinds)
        nowhere += kind.number;
    if (!first && (report.ways.sum() != links.taken || report.ways.nowhere != nowhere)) {
        ++report.names.different;
        first = check_failure{false, "name", "count", {}, {}, {}, {}, {}, {}, {}};
    }
    if (first)
        first->report = report;
    return first;
}

} // namespace khaoz::worlddata::map::check
