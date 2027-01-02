#include "folder_reach.hpp"

#include "building_intent.hpp"
#include "folder_digests.hpp"
#include "folder_hash.hpp"
#include "folder_reach_sources.hpp"
#include "folder_refusal.hpp"
#include "prefab_set.hpp"
#include "scene_capture_checks.hpp"
#include "search_margin.hpp"
#include "thing_digests.hpp"
#include "water_block.hpp"

#include <algorithm>
#include <array>
#include <map>
#include <optional>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map {
namespace {

constexpr effective_transform standing_still{0, 0, 0, 0, 1};
constexpr std::array<std::string_view, 4> chain_members{"lowerChain", "upperChain", "bandBottom", "bandTop"};

class reach_finder {
  public:
    reach_finder(const fp::FpScope& scope, const map_pieces& pieces, const page_sources& sources,
                 folder_buildings& buildings, folder_budget& budget, folder_reach_sources* extra)
        : scope_(scope), pieces_(pieces), sources_(sources), buildings_(buildings), budget_(budget), extra_(extra) {}

    reach_rows find() {
        // A thing is hashed after the chains that it names.
        const budget_room hashing(budget_, hash_room);
        for (std::size_t at = 0; at < pieces_.squares.size(); ++at) {
            square_ = &pieces_.squares[at];
            index_ = at;
            const budget_room room(budget_, rows_room(*square_));
            const auto rows = rows_of(*square_);
            const thing_digests digests(scope_, rows);
            digests_ = &digests;
            add_objects();
            add_buildings(sources_.buildings(at));
            add_lights();
            add_water();
            add_ground();
            if (extra_)
                extra_->standalone(*square_, sources_);
        }
        std::ranges::sort(found_.rows, [](const reach_entry& a, const reach_entry& b) { return page_before(a, b); });
        return std::move(found_);
    }

  private:
    struct named_row {
        thing_kind kind;
        std::string_view id;
        std::string_view anchor = "null";
        bool patch = false;
        bool turned = false;
    };

    template <typename Digest> void add(const named_row& row, const reach_area& area, const Digest& digest) {
        const auto home = square_->place;
        if (!area.leaves(home) && !row.turned)
            return;
        const auto squares = area.squares();
        // Room for the row and for the older half of the list while it grows.
        if (squares > budget_.left() / (3 * sizeof(reach_entry)) || !budget_.charge(squares * 3 * sizeof(reach_entry)))
            throw budget_exceeded{};
        reach_entry entry{};
        entry.owner = home;
        entry.box = area.box;
        entry.id = row.id;
        entry.anchor = row.anchor;
        entry.kind = row.kind;
        entry.patch = row.patch;
        entry.turned = row.turned;
        entry.digest = digest_bytes<short_digest>(digest());
        for (auto z = area.first.z; z <= area.last.z; ++z)
            for (auto x = area.first.x; x <= area.last.x; ++x)
                if (entry.square = {x, z}; entry.square != home || row.turned)
                    found_.rows.push_back(entry);
    }

    /// Runs the work on every row of a list, and lets an answer name the row.
    template <typename Work> void each(thing_list list, const Work& work) {
        const auto rows = square_->of(list);
        for (std::size_t at = 0; at < rows.size(); ++at)
            with_models(square_->row_of(list, at), thing_list_names[static_cast<std::size_t>(list)], rows[at],
                        [&] { work(at, rows[at]); });
    }

    void add_objects() {
        const typed_rows<prefab_set_block> attachments(sources_.form(), *square_, thing_list::attachment, budget_);
        each(thing_list::placement, [&](std::size_t at, std::string_view row) {
            const object_row object(scope_, row);
            const auto own = attachments_of(attachments, object.id);
            const auto pose = sources_.pose("Placement", object.id).value_or(object.seat());
            if (extra_)
                extra_->placement(object, row, pose, square_->place);
            const auto* parts = sources_.object(index_, at);
            searched_thing found;
            if (parts != nullptr) {
                found = searched_box(scope_, *parts, places_);
                add_paint_links(*parts, thing_kind::placement, object.id);
            }
            add({.kind = thing_kind::placement, .id = canonical_object(row).at("id"), .turned = found.turned},
                widened_area(found.box
                                 ? *found.box
                                 : buildings_.object({object.value, pose, own}, budget_, {extra_, square_->place, {}})),
                [&] { return digests_->placement(row, parts != nullptr ? followed_by(*parts) : outside_things{}); });
        });
    }

    /// What the digest of a building or of an object takes of the things that it follows outside.
    outside_things followed_by(const standing_parts& parts) {
        outside_things outside;
        std::map<std::string_view, effective_transform, ordinal_less> floors;
        const auto stand_on = [&](const floor_points& points_by_floor) {
            for (const auto& [name, points] : points_by_floor)
                if (const auto floor = places_.floor(name); floor && floor->pose)
                    floors.emplace(name, *floor->pose);
        };
        stand_on(parts.outside);
        for (const auto& name : parts.names)
            if (const auto* chain = sources_.chain(name)) {
                stand_on(ends_of(*chain));
                outside.chains.push_back(chain_digest(*chain));
            }
        outside.floors.assign(floors.begin(), floors.end());
        for (const auto& paint : parts.paints)
            if (const auto target = sources_.paint_frame(paint.target))
                outside.paint.push_back(*target);
        std::ranges::sort(outside.paint, ordinal_less{}, &paint_dependency::id);
        const auto repeated = std::ranges::unique(outside.paint, {}, &paint_dependency::id);
        outside.paint.erase(repeated.begin(), repeated.end());
        return outside;
    }

    void add_paint_links(const standing_parts& parts, thing_kind kind, std::string_view owner) {
        if (extra_ == nullptr)
            return;
        for (const auto& paint : parts.paints)
            extra_->paint(kind, owner, square_->place, paint.target);
    }

    void add_buildings(std::span<const standing_parts> buildings) {
        each(thing_list::instance, [&](std::size_t at, std::string_view row) {
            const auto id = canonical_object(row).at("id");
            const auto& parts = buildings[at];
            if (!parts.paints.empty())
                add_paint_links(parts, thing_kind::instance, canonical_decoded(id));
            if (const auto found = searched_box(scope_, parts, places_); found.box)
                add({.kind = thing_kind::instance, .id = id, .turned = found.turned}, widened_area(*found.box),
                    [&] { return digests_->instance(row, followed_by(parts)); });
        });
    }

    void add_lights() {
        const typed_rows<building_intent_block> typed(sources_.form(), *square_, thing_list::light, budget_);
        each(thing_list::light, [&](std::size_t at, std::string_view row) {
            const auto& light = typed->data().lights[at];
            auto pose = sources_.pose("Light", light.id);
            if (!pose)
                pose = light.owner ? sources_.seat(light.owner->id) : standing_still;
            add({thing_kind::light, canonical_object(row).at("id")},
                widened_area(light_box(light.position, light.radius, *pose)), [&] { return digests_->light(row); });
        });
    }

    void add_water() {
        const typed_rows<water_block> typed(sources_.form(), *square_, thing_list::water, budget_);
        each(thing_list::water, [&](std::size_t at, std::string_view row) {
            const auto& body = typed->bodies()[at];
            const auto points = points_of(body.domain, sources_.pose("WaterBody", body.id));
            add({thing_kind::water, canonical_object(row).at("id")}, area_of(std::span(&points, 1)),
                [&] { return digests_->water(row); });
        });
    }

    void add_ground() {
        const auto patches = square_->patches();
        for (std::size_t at = 0; at < patches.size(); ++at)
            at_row(square_->patch_row(at), [&] { add_patch(patches[at]); });
    }

    void add_patch(std::string_view row) {
        const budget_room room(budget_, row_form::typed_bytes(row.size()));
        const auto typed = row_form::read_patch(row);
        const auto& patch = typed.data();
        const canonical_object text(row);
        const canonical_object key(text.at("key"));
        const auto& anchor = found_.texts.emplace_back(std::string("[")
                                                           .append(key.at("surfaceId"))
                                                           .append(",")
                                                           .append(key.at("slotX"))
                                                           .append(",")
                                                           .append(key.at("slotZ"))
                                                           .append("]"));
        const auto& frame = sources_.frame(patch.key.surface_id);
        const auto pose = sources_.pose("Surface", patch.key.surface_id);
        const auto count = found_.rows.size();
        const auto target = sources_.paint_target(patch.key.surface_id);
        const auto digest = [&] { return digests_->patch(row, target); };
        if (const auto floor = key.at("surfaceId"); !target && pieces_.settings.surface_digest(floor) != nullptr) {
            const auto points = points_of(patch, frame, pose);
            add({thing_kind::surface, floor, anchor, true}, area_of(std::span(&points, 1)), digest);
        } else {
            // Paint without a pose of its own lies where the painted floor stands.
            const auto stands = pose || !target ? pose : target->pose;
            const auto cell = target ? painted_cell_metres(scope_, *target) : 0.0;
            const auto cells = pose && target ? search_margin::posed_paint_cells : search_margin::turned_cells;
            add({thing_kind::surface, floor, anchor, true, is_turned(stands) || (target && is_turned(target->pose))},
                search_area(scope_, patch, frame, stands, {.painted_cell = cell, .cells = cells}), digest);
        }
        const auto records = canonical_items(text.at("records"));
        for (std::size_t record = 0; record < records.size(); ++record)
            add_record(anchor, patch.records[record], records[record]);
        if (count == found_.rows.size())
            found_.texts.pop_back();
        else if (!budget_.charge(listed_text + anchor.capacity() + 1))
            throw budget_exceeded{};
    }

    void add_record(std::string_view anchor, const topology_record& record, std::string_view row) {
        std::vector<lattice_points> parts;
        const canonical_object text(row);
        if (const auto* prism = std::get_if<prism_domain>(&record.value)) {
            parts.push_back(points_of(prism->footprint, sources_.pose("Record", record.id)));
        } else {
            floor_points floors;
            add_points(floors, record);
            add_chains(floors, text);
            // A link lies where the things lie that it names, as in the incidence of format 9.
            if (std::holds_alternative<vertical_link>(record.value))
                for (const auto member : link_members)
                    for (const auto reference : canonical_elements(text.at(member))) {
                        const auto& named = sources_.linked(reference);
                        add_ends(floors, named);
                        add_chains(floors, canonical_object(named.row));
                    }
            for (auto& [floor, points] : floors)
                parts.push_back({sources_.frame(floor), std::move(points), sources_.pose("Surface", floor)});
        }
        if (parts.empty())
            return;
        // Format 9 names no prism at a patch because of a border that both share.
        const bool inside = std::holds_alternative<prism_domain>(record.value);
        const auto area = inside ? area_of(parts) : with_borders(area_of(parts));
        add({thing_kind::record, text.at("id"), anchor}, area, [&] { return digests_->record(row, digest_sources()); });
        if (auto wide = wide_record_of(text.at("id"), area)) {
            if (!budget_.charge(3 * sizeof(wide_record) + wide->id.capacity()))
                throw budget_exceeded{};
            found_.wide.push_back(*std::move(wide));
        }
    }

    void add_ends(floor_points& floors, const chain_row& named) {
        for (const auto& [floor, points] : ends_of(named)) {
            auto& all = floors[floor];
            all.insert(all.end(), points.begin(), points.end());
        }
    }
    /// The chains that a strip or a portal follows.
    void add_chains(floor_points& floors, const canonical_object& row) {
        for (const auto member : chain_members)
            if (const auto reference = row.find(member); reference && *reference != "null")
                add_ends(floors, sources_.chain(*reference));
    }

    [[nodiscard]] thing_sources digest_sources() {
        return {[this](std::string_view floor) { return sources_.moved_floor(floor); },
                [this](std::string_view reference) { return chain_digest(sources_.chain(reference)); }};
    }

    /// The points that make the box of a chain, because many strips can follow a long one.
    const floor_points& ends_of(const chain_row& chain) {
        const auto [found, added] = ends_.try_emplace(&chain);
        if (added)
            for (const auto& [floor, points] : chain.points) {
                budget_room_.charge(256 + floor.size() + 8 * sizeof(lattice_address));
                found->second.emplace(floor, sources_.has_floor(floor) ? outermost(sources_.frame(floor), points,
                                                                                   sources_.pose("Surface", floor))
                                                                       : std::vector<lattice_address>());
            }
        return found->second;
    }

    std::string chain_digest(const chain_row& chain) {
        if (const auto known = chains_.find(chain.row.data()); known != chains_.end())
            return known->second;
        // A digest with its node of the map.
        budget_room_.charge(128);
        // Of its square a chain takes only the row that moves it, so many chains never read the square again.
        square_rows rows;
        if (const auto moved = sources_.moved_record(canonical_object(chain.row).at("id")))
            rows.things[static_cast<std::size_t>(thing_list::transform)].push_back(*moved);
        // A point takes less room than the text that names its floor.
        const budget_room room(budget_, 512 + 2 * chain.row.size());
        return chains_.emplace(chain.row.data(), thing_digests(scope_, rows).record(chain.row, digest_sources()))
            .first->second;
    }

    const fp::FpScope& scope_;
    const map_pieces& pieces_;
    const page_sources& sources_;
    folder_buildings& buildings_;
    folder_budget& budget_;
    folder_reach_sources* extra_;
    const square_pieces* square_ = nullptr;
    std::size_t index_ = 0;
    const thing_digests* digests_ = nullptr;
    /// The digests of chains by the place of their rows, because many strips name one chain.
    std::map<const char*, std::string> chains_;
    std::map<const chain_row*, floor_points> ends_;
    /// For the two tables of chains.
    growing_room budget_room_{budget_};
    const outside_places places_{[this](std::string_view floor) -> std::optional<outside_places::standing_floor> {
                                     if (!sources_.has_floor(floor))
                                         return std::nullopt;
                                     return outside_places::standing_floor{sources_.frame(floor),
                                                                           sources_.pose("Surface", floor)};
                                 },
                                 [this](const standing_parts::outside_name& name) -> const floor_points* {
                                     const auto* chain = sources_.chain(name);
                                     return chain != nullptr ? &ends_of(*chain) : nullptr;
                                 },
                                 [this](std::string_view owner) { return sources_.seat(owner); }};
    reach_rows found_;
};

} // namespace

reach_rows find_reach(const fp::FpScope& scope, const map_pieces& pieces, const page_sources& sources,
                      folder_buildings& buildings, folder_budget& budget, folder_reach_sources* extra) {
    budget_scope charged(budget);
    const auto held = extra != nullptr ? extra->held() : 0;
    auto found = reach_finder(scope, pieces, sources, buildings, budget, extra).find();
    std::uint64_t kept = found.rows.capacity() * sizeof(reach_entry) + (extra != nullptr ? extra->held() - held : 0);
    for (const auto& text : found.texts)
        kept += listed_text + text.capacity() + 1;
    kept += found.wide.capacity() * sizeof(wide_record);
    for (const auto& record : found.wide)
        kept += record.id.capacity();
    charged.keep(kept);
    return found;
}

} // namespace khaoz::worlddata::map
