#include "folder_check_links.hpp"

#include "canonical_text.hpp"
#include "folder_back_entry.hpp"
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
std::optional<thing_kind> page_kind(check_kind kind) {
    const auto found = std::ranges::find(page_kinds, kind, &std::pair<thing_kind, check_kind>::second);
    return found == page_kinds.end() ? std::nullopt : std::optional(found->first);
}

bool before(square_place a, square_place b) { return place_order(a, b) < 0; }

/// A page rounds a box outward to whole centimetres before it lists the squares.
bool touches(const scene_box& box, square_place square) {
    constexpr double margin = 0.02;
    const double x = square.x * double{square_metres}, z = square.z * double{square_metres};
    return box.min_x - margin <= x + square_metres && box.max_x + margin >= x &&
           box.min_z - margin <= z + square_metres && box.max_z + margin >= z;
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
    if (const auto kind = kind_of_list(list))
        homes_.push_back({{*kind, text(name_of_row(list, canonical_object(row), layer))}, square});
}

void folder_places::add_patch(const surface_patch& patch, square_place square) {
    const auto& data = patch.data();
    homes_.push_back({{check_kind::patch, text(scene_patch_id(data.key))}, square});
    used_.push_back({{check_kind::surface, text(data.key.surface_id)}, square});
    for (const auto& record : data.records)
        homes_.push_back({{check_kind::record, text(record.id)}, square});
}

void folder_places::add_chunk(std::string_view layer, square_place square) {
    used_.push_back({{check_kind::plant_layer, text(layer)}, square});
}

void folder_places::add_reach(const reach_page& page) {
    const auto name = [&](thing_kind kind, std::string_view id) {
        return link_name{kind_of(kind), text(canonical_decoded(id))};
    };
    for (const auto& row : page.things) {
        if (!row.patch) {
            reached_.push_back({name(row.kind, row.id), row.square, row.owner});
            continue;
        }
        std::array<std::string_view, 3> slot{};
        static_cast<void>(canonical_cells(row.anchor, slot));
        const auto floor = canonical_decoded(slot[0]);
        const patch_key_view key{floor, canonical_int64(canonical_inside(slot[1])).value_or(0),
                                 canonical_int64(canonical_inside(slot[2])).value_or(0)};
        reached_.push_back({{check_kind::patch, text(scene_patch_id(key))}, row.square, row.owner});
    }
    for (const auto& row : page.names)
        names_.push_back({row.square, row.owner, name(row.kind, row.id), {}});
    for (const auto& row : page.backs)
        backs_.push_back({row.square, row.source_square, name(row.target_kind, row.target_id),
                          name(row.source_kind, row.source_id)});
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

void folder_places::expect(const map_link& link, name_list& names, name_list& backs) const {
    const auto* home = link.home ? find(*link.home) : nullptr;
    const auto* row = find(link.row);
    if (home == nullptr || home->used_with || row == nullptr)
        return;
    const auto one = [&](square_place square) {
        if (square == home->square)
            return;
        if (!link.led)
            names.push_back({square, home->square, link.target, {}});
        const auto source = page_kind(link.holder.kind), target = page_kind(link.target.kind);
        const bool stands_alone = link.home == link.target &&
                                  (link.target.kind == check_kind::record || link.target.kind == check_kind::surface);
        if (source && target && !stands_alone && can_link_back({*source, *target}) &&
            (link.holder.kind != check_kind::surface || link.row.kind == check_kind::instance))
            backs.push_back({home->square, square, link.target, link.holder});
    };
    if (!row->used_with) {
        one(row->square);
        return;
    }
    for (const auto& use : std::ranges::equal_range(used_, *row->used_with, link_name_less{}, &used_square::by))
        one(use.square);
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
        link_gap gap{kind, lost, {}, {}, row.target.kind, std::string(row.target.id), row.square, row.home};
        const auto held_by = [&](link_name holder) {
            gap.holder = holder.kind;
            gap.holder_name = holder.id;
        };
        if (kind == check_kind::back_link)
            held_by(row.source);
        else if (lost)
            for (const auto& link : links.links)
                if (const auto* place = find(link.row);
                    link.target == row.target && !link.led && place != nullptr && place->square == row.square)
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
    const auto gap = [](link_name thing, square_place square, square_place home, bool missing) {
        return failure_of(
            {check_kind::box, missing, thing.kind, std::string(thing.id), std::nullopt, {}, square, home});
    };
    // A line on a border may count on one side or on both, so only what lies clearly inside a square is asked for.
    const auto squares = [](double low, double high) {
        constexpr double margin = 0.001;
        const auto at = [](double metres) {
            return static_cast<std::int32_t>(std::clamp(std::floor(metres / square_metres), -32768.0, 32767.0));
        };
        return low + 2 * margin < high ? std::pair(at(low + margin), at(high - margin))
                                       : std::pair(at((low + high) / 2), at((low + high) / 2));
    };
    // A page has one box for a thing with all its parts.
    std::pmr::map<link_name, scene_box, link_name_less> whole(reached_.get_allocator());
    for (const auto& [thing, box] : links.boxes) {
        const auto* home = find(thing);
        if (home == nullptr || std::ranges::find(with_row, thing.kind) == with_row.end())
            continue;
        if (const auto [known, added] = whole.try_emplace(thing, box); !added)
            known->second = scene_union(known->second, box);
        const auto [west, east] = squares(box.min_x, box.max_x);
        const auto [south, north] = squares(box.min_z, box.max_z);
        for (auto z = south; z <= north; ++z)
            for (auto x = west; x <= east; ++x) {
                const square_place square{x, z};
                if (square == home->square)
                    continue;
                const reached wanted{thing, square, home->square};
                const bool there = std::ranges::binary_search(reached_, wanted, [](const reached& a, const reached& b) {
                    const auto order = link_order(a.thing, b.thing);
                    return order != 0 ? order < 0 : before(a.square, b.square);
                });
                ++(there ? count.equal : count.different);
                if (!there && !first)
                    first = gap(thing, square, home->square, true);
            }
    }
    for (const auto& row : reached_) {
        if (const auto box = whole.find(row.thing); box != whole.end() && touches(box->second, row.square))
            continue;
        ++count.different;
        if (first)
            continue;
        first = gap(row.thing, row.square, row.home, false);
    }
    return first;
}

std::optional<check_failure> folder_places::compare(const map_links& links, check_report& report) {
    sort();
    report.names = links.followed;
    name_list names(names_.get_allocator()), backs(names_.get_allocator());
    for (const auto& link : links.links) {
        ++report.links[static_cast<std::size_t>(link.target.kind)];
        expect(link, names, backs);
    }
    std::optional<check_failure> first;
    if (links.unknown) {
        first = check_failure{false, "name", links.unknown->kind, {}, {}, {}, {}, {}, {}, {}};
        first->target = links.unknown;
    }
    for (auto next : {compare_names(check_kind::link, names, names_, links, report),
                      compare_names(check_kind::back_link, backs, backs_, links, report), compare_boxes(links, report)})
        if (!first)
            first = std::move(next);
    if (first)
        first->report = report;
    return first;
}

} // namespace khaoz::worlddata::map::check
