#include "folder_homes.hpp"

#include "folder_child_links.hpp"
#include "folder_numbers.hpp"
#include "folder_paint_homes.hpp"
#include "folder_refusal.hpp"
#include "map_json.hpp"
#include "map_text.hpp"
#include "verified_assets.hpp"

#include "../json/js_escape.hpp"
#include "../json/token_reader.hpp"

#include <algorithm>
#include <array>
#include <map>
#include <memory>
#include <optional>
#include <set>
#include <string>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

/// The lists whose rows have an id of their own.
constexpr std::array<std::pair<thing_list, thing_kind>, 11> named_lists{
    {{thing_list::placement, thing_kind::placement},
     {thing_list::instance, thing_kind::instance},
     {thing_list::light, thing_kind::light},
     {thing_list::marker, thing_kind::marker},
     {thing_list::spawn, thing_kind::spawn},
     {thing_list::player_spawn, thing_kind::player_spawn},
     {thing_list::roof_link, thing_kind::roof_link},
     {thing_list::roof_group, thing_kind::roof_group},
     {thing_list::storey, thing_kind::storey},
     {thing_list::surface, thing_kind::surface},
     {thing_list::water, thing_kind::water}}};

thing_kind quoted_kind(std::string_view quoted) { return kind_of_child(canonical_inside(quoted)); }

/// The exact bytes of a text in a row.
std::string quoted_text(std::string_view text) {
    std::string quoted("\"");
    json::append_escaped(quoted, text);
    return quoted.append("\"");
}

/// Whether map.json has a floor or a medium of this name, which has no square of its own.
bool in_settings(const folder_settings& settings, thing_kind kind, std::string_view id) noexcept {
    return (kind == thing_kind::surface && settings.surface_digest(id) != nullptr) ||
           (kind == thing_kind::medium && settings.medium_digest(id) != nullptr);
}

std::optional<std::int64_t> number_in(std::string_view quoted) { return canonical_int64(canonical_inside(quoted)); }

/// What a building or a transfer says of the name of a child, as the exact bytes of its row.
struct name_claim {
    /// Nothing for a name that a row has for itself.
    std::string_view instance;
    std::string_view binding;
    bool transfer = false;
    /// The building is gone and has left its living children to the map.
    bool left = false;
};

/// Each one has its place among those found. A stable sort would take a list that fails without a word.
struct found_name {
    home_row row;
    row_place at;
    std::size_t place;
    name_claim claim{};
};
struct found_number {
    number_entry entry;
    row_place at;
    std::size_t place;
};
struct found_area {
    std::string_view name;
    row_place at;
    std::size_t place;
};

int name_order(const id_entry& a, const id_entry& b) {
    if (const auto order = canonical_order(a.id, b.id); order != 0)
        return order;
    return static_cast<int>(a.kind) - static_cast<int>(b.kind);
}

/// The way in which a building writes its own name into the names of its children.
std::string escaped_name(std::string_view name) {
    constexpr std::string_view digits("0123456789ABCDEF");
    std::string text;
    text.reserve(3 * name.size());
    for (const char letter : name) {
        const auto unit = static_cast<unsigned char>(letter);
        const bool plain = (unit >= '0' && unit <= '9') || (unit >= 'A' && unit <= 'Z') ||
                           (unit >= 'a' && unit <= 'z') || unit == '-' || unit == '_';
        if (plain)
            text.push_back(letter);
        else
            text.append(1, '%').append(1, digits[unit / 16U]).append(1, digits[unit % 16U]);
    }
    return text;
}

/// The starts that the names of the children of one building can have.
class child_groups {
  public:
    child_groups(std::string_view instance, folder_budget& budget)
        // The longest is a name whose letters are all escaped, beside the name itself.
        : room_(budget, 4 * instance.size() + 64), made_(escaped_name(canonical_decoded(instance))),
          own_(canonical_inside(instance)) {}

    [[nodiscard]] std::string_view of(std::string_view name) const {
        constexpr std::string_view made("prefab/");
        const auto inside = canonical_inside(name);
        const auto starts = [&](std::size_t from, std::string_view building) {
            return inside.substr(from).starts_with(building) && inside.substr(from + building.size()).starts_with('/');
        };
        if (starts(0, own_))
            return inside.substr(0, own_.size());
        if (inside.starts_with(made) && starts(made.size(), made_))
            return inside.substr(0, made.size() + made_.size());
        return inside;
    }

  private:
    budget_room room_;
    std::string made_;
    std::string_view own_;
};

class name_finder {
  public:
    name_finder(const map_pieces& pieces, const verified_assets& models, folder_budget& budget)
        : pieces_(pieces), models_(models), budget_(budget) {}

    name_table find() {
        for (const auto& square : pieces_.squares) {
            square_ = square.place;
            add_things(square);
            const auto patches = square.patches();
            for (std::size_t at = 0; at < patches.size(); ++at) {
                const canonical_object patch(patches[at]);
                for (const auto record : canonical_elements(patch.at("records"))) {
                    const canonical_object row(record);
                    add_name(row.at("id"), thing_kind::record, square.patch_row(at), at);
                    names_.back().row.anchor = patch.at("key");
                    names_.back().row.type = row.at("type");
                }
            }
        }
        check_areas();
        auto names = sorted_names();
        return {std::move(names), sorted_numbers(), std::move(texts_)};
    }

  private:
    void charge(std::uint64_t bytes) {
        // Room for the row and for the older half of its list while it grows.
        if (!budget_.charge(3 * bytes))
            throw budget_exceeded{};
    }

    void add_name(std::string_view id, thing_kind kind, const row_place& at, std::size_t row,
                  std::string_view group = {}, bool kept = false) {
        if (!kept && in_settings(pieces_.settings, kind, id))
            refuse_row(at, folder_fault::number_refused);
        charge(sizeof(found_name));
        names_.push_back({{{id, square_, kind, kept}, group.empty() ? canonical_inside(id) : group, !group.empty()},
                          at,
                          names_.size()});
        names_.back().row.row = row;
    }

    void add_number(std::optional<std::int64_t> number, std::string_view id, thing_kind kind, const row_place& at,
                    bool kept) {
        if (!number)
            refuse_row(at, folder_fault::malformed);
        charge(sizeof(found_number));
        numbers_.push_back({{number.value_or(0), id, square_, kind, kept}, at, numbers_.size()});
    }

    void add_things(const square_pieces& things) {
        for (const auto& [list, kind] : named_lists) {
            const bool never_blank =
                kind == thing_kind::placement || kind == thing_kind::spawn || kind == thing_kind::player_spawn;
            const auto rows = things.of(list);
            for (std::size_t at = 0; at < rows.size(); ++at) {
                const auto id = canonical_object(rows[at]).at("id");
                if (never_blank)
                    refuse_blank(id, things.row_of(list, at));
                add_name(id, kind, things.row_of(list, at), at);
            }
        }
        const auto areas = things.of(thing_list::area);
        for (std::size_t at = 0; at < areas.size(); ++at) {
            const found_area area{canonical_object(areas[at]).at("name"), things.row_of(thing_list::area, at),
                                  areas_.size()};
            refuse_blank(area.name, area.at);
            charge(sizeof(found_area));
            areas_.push_back(area);
        }
        const auto taken = attached_resources(things);
        const auto objects = things.of(thing_list::placement);
        for (std::size_t at = 0; at < objects.size(); ++at) {
            const canonical_object row(objects[at]);
            if (const auto model = row.find("assetId"))
                add_brought(row.at("id"), taken, *model, things.row_of(thing_list::placement, at), at);
            if (const auto number = row.find("numericId"))
                add_number(number_in(*number), row.at("id"), thing_kind::placement,
                           things.row_of(thing_list::placement, at), false);
        }
        const auto buildings = things.of(thing_list::instance);
        for (std::size_t at = 0; at < buildings.size(); ++at) {
            const canonical_object row(buildings[at]);
            const child_groups groups(row.at("id"), budget_);
            const bool gone = row.is_true("removed"), left = gone && row.is_true("unpacked");
            for (const auto binding : canonical_elements(canonical_object(row.at("bindings")).at("entries"))) {
                add_child(binding, groups, gone, things.row_of(thing_list::instance, at), at);
                names_.back().row.bringer = thing_list::instance;
                names_.back().claim = {row.at("id"), binding, false,
                                       left && !canonical_object(binding).is_true("removed")};
            }
        }
        const auto transfers = things.of(thing_list::transfer);
        for (std::size_t at = 0; at < transfers.size(); ++at) {
            // A transfer owns nothing. What it has handed over is alive only through a row of its own.
            const canonical_object row(transfers[at]);
            add_child(row.at("binding"), child_groups(row.at("instanceId"), budget_), true,
                      things.row_of(thing_list::transfer, at), at);
            names_.back().claim = {row.at("instanceId"), row.at("binding"), true};
        }
    }

    /// An object, the kind of an attachment and its resource, all as the exact bytes of a row.
    using attached = std::set<std::array<std::string_view, 3>>;

    /// What stands as rows of its own and comes no longer out of a model.
    attached attached_resources(const square_pieces& things) {
        attached taken;
        for (const auto text : things.of(thing_list::attachment)) {
            charge(128);
            const canonical_object row(text);
            taken.insert({row.at("placementId"), row.at("kind"), row.at("resourceId")});
        }
        return taken;
    }

    /// The floors, rooms and lights that the model of an object brings, under the names that format 9 gives them.
    void add_brought(std::string_view object, const attached& taken, std::string_view model, const row_place& at,
                     std::size_t row) {
        const auto* asset = models_.graph().find_asset(canonical_decoded(model));
        if (asset == nullptr)
            return;
        const auto add = [&](std::string_view resource, std::string_view child, thing_kind kind) {
            charge(listed_text + 2 * (object.size() + 6 * (resource.size() + child.size())));
            auto& name = texts_.emplace_back(object.substr(0, object.size() - 1));
            for (const auto part : {resource, child}) {
                name.push_back('/');
                json::append_escaped(name, part);
            }
            name.push_back('"');
            add_name(name, kind, at, row);
            names_.back().row.object = object;
            names_.back().row.bringer = thing_list::placement;
        };
        const auto comes_from_model = [&](std::string_view kind, std::string_view resource) {
            return !taken.contains({object, kind, quoted_text(resource)});
        };
        for (const auto& resource : asset->support_resource_ids)
            if (const auto* support = models_.find_support(resource);
                support != nullptr && comes_from_model("\"Support\"", resource)) {
                for (const auto& surface : support->surfaces)
                    add(resource, surface.id, thing_kind::surface);
                for (const auto& patch : support->patches)
                    for (const auto& record : patch.data().records)
                        add(resource, record.id, thing_kind::record);
            }
        for (const auto& resource : asset->light_resource_ids)
            if (const auto* light = models_.find_light(resource);
                light != nullptr && comes_from_model("\"Light\"", resource))
                add(resource, light->id, thing_kind::light);
    }

    void add_child(std::string_view text, const child_groups& groups, bool only_kept, const row_place& at,
                   std::size_t row) {
        const canonical_object binding(text);
        const auto id = binding.at("worldId");
        const auto kind = quoted_kind(canonical_object(binding.at("child")).at("kind"));
        const bool kept = only_kept || binding.is_true("removed");
        add_name(id, kind, at, row, groups.of(id), kept);
        if (const auto number = binding.find("numericId"); number && *number != "null")
            add_number(number_in(*number), id, kind, at, kept);
    }

    static void refuse_blank(std::string_view name, const row_place& at) {
        if (blank(canonical_decoded(name)))
            refuse_row(at, folder_fault::malformed);
    }

    /// People and scripts find an area by its name alone, so it stands once in the whole map.
    void check_areas() {
        std::ranges::sort(areas_, [](const found_area& a, const found_area& b) {
            const auto order = a.name <=> b.name;
            return order != 0 ? order < 0 : a.place < b.place;
        });
        const auto twice = std::ranges::adjacent_find(areas_, {}, &found_area::name);
        if (twice != areas_.end())
            refuse_row(std::next(twice)->at, folder_fault::number_refused);
    }

    /// A building and a transfer share a name only when the transfer hands over what that building has left.
    void check_claims() const {
        const found_name *building = nullptr, *transfer = nullptr;
        for (const auto& name : names_) {
            const auto another = [&](const found_name* known) {
                return known != nullptr && name_order(known->row.entry, name.row.entry) != 0;
            };
            if (another(building))
                building = nullptr;
            if (another(transfer))
                transfer = nullptr;
            if (name.claim.instance.empty())
                continue;
            auto& known = name.claim.transfer ? transfer : building;
            if (known != nullptr)
                refuse_row(name.at, folder_fault::number_refused);
            known = &name;
            if (building != nullptr && transfer != nullptr &&
                (!building->claim.left || building->claim.instance != transfer->claim.instance ||
                 building->claim.binding != transfer->claim.binding))
                refuse_row(transfer->at, folder_fault::number_refused);
        }
    }

    std::vector<home_row> sorted_names() {
        // A living name comes before the kept ones, and of those the last one found counts.
        std::ranges::sort(names_, [](const found_name& a, const found_name& b) {
            if (const auto order = name_order(a.row.entry, b.row.entry); order != 0)
                return order < 0;
            return a.row.entry.kept != b.row.entry.kept ? b.row.entry.kept : a.place < b.place;
        });
        check_claims();
        std::vector<home_row> homes;
        homes.reserve(names_.size());
        for (const auto& name : names_) {
            const auto& entry = name.row.entry;
            const bool again = !homes.empty() && name_order(homes.back().entry, entry) == 0;
            // The name out of a model is in no page, so a kept one stays beside it.
            if (!again || (entry.kept && !homes.back().object.empty()))
                homes.push_back(name.row);
            else if (!entry.kept)
                refuse_row(name.at, folder_fault::number_refused);
            else if (homes.back().entry.kept)
                homes.back() = name.row;
        }
        return homes;
    }

    std::vector<number_entry> sorted_numbers() {
        std::ranges::sort(numbers_, [](const found_number& a, const found_number& b) {
            if (a.entry.number != b.entry.number)
                return a.entry.number < b.entry.number;
            return a.entry.kept != b.entry.kept ? b.entry.kept : a.place < b.place;
        });
        std::vector<number_entry> numbers;
        numbers.reserve(numbers_.size());
        for (const auto& [entry, at, place] : numbers_) {
            if (!may_stand(entry.number))
                refuse_row(at, folder_fault::number_refused, entry.number);
            const bool again = !numbers.empty() && numbers.back().number == entry.number;
            if (!again)
                numbers.push_back(entry);
            else if (!entry.kept || numbers.back().id != entry.id)
                refuse_row(at, folder_fault::number_refused, entry.number);
            else if (numbers.back().kept)
                numbers.back() = entry;
        }
        return numbers;
    }

    /// Whether the square that a number names has given it.
    [[nodiscard]] bool may_stand(std::int64_t number) const {
        const auto given = given_by(number);
        if (!given)
            return number >= 1 && number <= pieces_.settings.old_mark();
        const auto found = std::ranges::lower_bound(
            pieces_.squares, given->square, [](square_place a, square_place b) { return place_order(a, b) < 0; },
            &square_pieces::place);
        return found != pieces_.squares.end() && found->place == given->square && found->things &&
               given->count <= found->things->mark;
    }

    const map_pieces& pieces_;
    const verified_assets& models_;
    folder_budget& budget_;
    square_place square_{};
    std::deque<std::string> texts_;
    std::vector<found_name> names_;
    std::vector<found_number> numbers_;
    std::vector<found_area> areas_;
};

struct loose_name {
    thing_kind kind;
    std::string_view id;
    /// The patch in which a room or a line must stand. A reader finds its square from there.
    std::string_view anchor{};
    /// The member that names a record of the ground, which says what the record must be.
    std::string_view member{};
    /// Whether only a row of the map itself will do. Format 9 saves no other name in the ground or under an object.
    bool own = false;
};

/// Whether a record of this type can stand where the member names it.
bool fits_member(const loose_name& name, std::string_view type) {
    constexpr std::array<std::pair<std::string_view, std::string_view>, 17> types{{{"lowerChain", R"("chain")"},
                                                                                   {"upperChain", R"("chain")"},
                                                                                   {"bandBottom", R"("chain")"},
                                                                                   {"bandTop", R"("chain")"},
                                                                                   {"fromSpace", R"("space")"},
                                                                                   {"toSpace", R"("space")"},
                                                                                   {"upperSpace", R"("space")"},
                                                                                   {"lowerSpace", R"("space")"},
                                                                                   {"space", R"("space")"},
                                                                                   {"parent", R"("space")"},
                                                                                   {"aliasOf", R"("space")"},
                                                                                   {"parentSpace", R"("space")"},
                                                                                   {"walls", R"("strip")"},
                                                                                   {"portals", R"("portal")"},
                                                                                   {"links", R"("link")"},
                                                                                   {"opening", R"("opening")"},
                                                                                   {"openings", R"("opening")"}}};
    const auto rows = std::span(types);
    if (const auto found = std::ranges::find(rows, name.member, &std::pair<std::string_view, std::string_view>::first);
        found != rows.end())
        return found->second == type;
    // What is left names the owner of the shape of a link.
    return type != R"("space")" && type != R"("footprint")" && type != R"("link")";
}

/// Gives the names in one row that carry neither a square nor a slot of a floor in map.json, each while it is read.
template <typename Work> class loose_names {
  public:
    loose_names(const folder_settings& settings, const Work& work) noexcept : settings_(settings), work_(work) {}

    /// The names in the ground, in an indoor floor and the floor of an object are of the map itself.
    void walk_row(thing_list list, std::string_view row) const { walk(row, list == thing_list::placement, {}); }
    void walk_patch(std::string_view row) const { walk(row, true, {}); }
    void walk_settings(std::string_view row) const { walk(row, false, {}); }

  private:
    void walk(std::string_view text, bool own, std::string_view member) const {
        if (text.starts_with('[')) {
            for (const auto item : canonical_elements(text))
                walk(item, own, member);
        } else if (text.starts_with('{')) {
            const canonical_object object(text);
            const auto members = object.members();
            if (members.size() == 3 && object.find("scope") && object.find("kind") && object.find("id")) {
                if (object.at("scope") == "\"World\"")
                    add({quoted_kind(object.at("kind")), object.at("id")});
                return;
            }
            add_members(object, member, own);
            // A border of a room holds the name of its record one step deeper.
            for (const auto& next : members)
                walk(next.value, own || next.name == "indoorSpan", next.name == "record" ? member : next.name);
        }
    }

    void add(const loose_name& name) const {
        if (!in_settings(settings_, name.kind, name.id))
            work_(name);
    }

    void add_members(const canonical_object& object, std::string_view member, bool own) const {
        constexpr std::array<std::pair<std::string_view, thing_kind>, 5> names{
            {{"surfaceId", thing_kind::surface},
             {"paintTargetSurfaceId", thing_kind::surface},
             {"spaceId", thing_kind::record},
             {"storeyId", thing_kind::storey},
             {"instanceId", thing_kind::instance}}};
        for (const auto& [name, kind] : names)
            if (const auto id = object.find(name); id && id->starts_with('"') && *id != "\"\"")
                add({kind, *id, {}, {}, own && kind == thing_kind::surface});
        if (const auto child = object.find("localChild"))
            add({quoted_kind(canonical_object(*child).at("kind")), object.at("worldId")});
        if (const auto anchor = object.find("anchor"); object.members().size() == 2 && anchor && object.find("id"))
            work_(loose_name{thing_kind::record, object.at("id"), *anchor, member, own});
    }

    const folder_settings& settings_;
    const Work& work_;
};

/// Whether a row may name this home. Only the ground is strict about the patch and the type of a record.
bool may_name(const loose_name& name, const home_row* home) {
    if (home == nullptr || home->entry.kept)
        return false;
    if (!name.own)
        return true;
    return !home->from_building && home->object.empty() &&
           (name.anchor.empty() || (home->anchor == name.anchor && fits_member(name, home->type)));
}

/// Whether one building or the model of one object brings both.
bool brought_together(const home_row& home, const home_row* other) {
    return other != nullptr && home.bringer && home.bringer == other->bringer && home.row == other->row &&
           home.entry.square == other->entry.square;
}

/// What a person calls the row, by the first of its members that is a name.
named_thing name_of_row(std::string_view list, const canonical_object& row) {
    for (const std::string_view member : {"id", "name", "ownerId", "resourceId", "instanceId"})
        if (const auto name = row.find(member))
            return {list, canonical_decoded(*name)};
    for (const auto& [member, name] :
         {std::pair<std::string_view, std::string_view>{"owner", "id"}, {"key", "surfaceId"}})
        if (const auto inside = row.find(member))
            return {list, canonical_decoded(canonical_object(*inside).at(name))};
    return {list, {}};
}

named_thing named_target(const loose_name& target) {
    return {thing_kind_names[static_cast<std::size_t>(target.kind)], canonical_decoded(target.id)};
}

[[noreturn]] void refuse_target(const row_place& place, std::string_view list, std::string_view row,
                                const loose_name& target) {
    refuse_missing(place, {name_of_row(list, canonical_object(row)), named_target(target)});
}

/// What must stand beside a row, or in map.json when it is a medium.
std::optional<loose_name> owner_of(thing_list list, const canonical_object& row) {
    if (list == thing_list::attachment)
        return loose_name{thing_kind::placement, row.at("placementId")};
    if (list == thing_list::water)
        return loose_name{thing_kind::medium, row.at("medium")};
    if (list == thing_list::transform)
        return loose_name{quoted_kind(row.at("kind")), row.at("ownerId")};
    return std::nullopt;
}

/// What the rows of map.json name outside of it. Such a name counts in every square that uses the row.
class settings_links {
  public:
    settings_links(const folder_settings& settings, const name_table& names, folder_budget& budget)
        : settings_(settings), names_(names), budget_(budget) {
        for (const auto floor : settings.surfaces()) {
            const canonical_object row(floor);
            if (auto homes = homes_in("surface", row, floor); !homes.empty())
                floors_.emplace(row.at("id"), std::move(homes));
        }
        for (const auto& layer : settings.layers())
            if (auto homes = homes_in("plantLayer", canonical_object(layer.row), layer.row); !homes.empty())
                layers_.emplace(layer.number, std::move(homes));
    }

    /// Of a floor by the exact bytes of its id.
    [[nodiscard]] std::span<const home_row* const> of_floor(std::string_view floor) const {
        const auto found = floors_.find(floor);
        return found == floors_.end() ? std::span<const home_row* const>() : std::span(found->second);
    }
    [[nodiscard]] std::span<const home_row* const> of_layer(std::int32_t layer) const {
        const auto found = layers_.find(layer);
        return found == layers_.end() ? std::span<const home_row* const>() : std::span(found->second);
    }

  private:
    std::vector<const home_row*> homes_in(std::string_view kind, const canonical_object& members,
                                          std::string_view row) {
        std::vector<const home_row*> homes;
        const auto add = [&](const loose_name& target) {
            const auto* home = names_.home_for(target.kind, target.id);
            if (!may_name(target, home)) {
                folder_failure failure{folder_fault::missing_target, {folder_kind::settings}};
                failure.names = std::make_shared<const failure_names>(
                    failure_names{{kind, canonical_decoded(members.at("id"))}, named_target(target)});
                throw folder_refused(std::move(failure));
            }
            // A node with the list, which grows to at most twice its size.
            if (!budget_.charge(256))
                throw budget_exceeded{};
            homes.push_back(home);
        };
        loose_names(settings_, add).walk_settings(row);
        return homes;
    }

    const folder_settings& settings_;
    const name_table& names_;
    folder_budget& budget_;
    std::map<std::string_view, std::vector<const home_row*>> floors_;
    std::map<std::int32_t, std::vector<const home_row*>> layers_;
};

} // namespace

const home_row* name_table::home_for(thing_kind kind, std::string_view id) const {
    const id_entry wanted{id, {}, kind, false};
    const auto found = std::ranges::lower_bound(
        ids, wanted, [](const id_entry& a, const id_entry& b) { return name_order(a, b) < 0; }, &home_row::entry);
    return found != ids.end() && name_order(found->entry, wanted) == 0 ? &*found : nullptr;
}

const home_row* name_table::living(thing_kind kind, std::string_view name) const {
    const auto* home = home_for(kind, quoted_text(name));
    return home == nullptr || home->entry.kept ? nullptr : home;
}

const home_row* name_table::own_row(thing_kind kind, std::string_view id) const {
    // Only the child of a building leaves a name behind.
    const auto* home = home_for(kind, id);
    return home == nullptr || home->from_building || !home->object.empty() ? nullptr : home;
}

const id_entry* name_table::find(thing_kind kind, std::string_view id) const {
    const auto* row = home_for(kind, id);
    return row == nullptr ? nullptr : &row->entry;
}

name_table find_names(const map_pieces& pieces, const verified_assets& models, folder_budget& budget) {
    budget_scope charged(budget);
    auto names = name_finder(pieces, models, budget).find();
    std::uint64_t kept = names.ids.capacity() * sizeof(home_row) + names.numbers.capacity() * sizeof(number_entry);
    for (const auto& text : names.texts)
        kept += listed_text + text.capacity() + 1;
    charged.keep(kept);
    return names;
}

std::vector<name_entry> find_references(const map_pieces& pieces, const name_table& names, const page_sources& sources,
                                        folder_budget& budget) {
    budget_scope charged(budget);
    require_paint_beside_floors(pieces, names, sources);
    const settings_links settings(pieces.settings, names, budget);
    std::vector<name_entry> references;
    const auto refer_from = [&](square_place square, const home_row& home) {
        if (home.entry.square == square)
            return;
        if (!budget.charge(3 * sizeof(name_entry)))
            throw budget_exceeded{};
        references.push_back({square, home.entry.square, home.entry.id, home.entry.kind});
    };
    for (std::size_t index = 0; index < pieces.squares.size(); ++index) {
        const auto& square = pieces.squares[index];
        const auto refer = [&](const home_row& home) { refer_from(square.place, home); };
        // The patch beside the name of a record leads to it when the record stands there, or when whoever brings the
        // record brings that floor too. The floor itself is in map.json or has a row of its own.
        const auto refer_record = [&](const home_row& home, bool same_patch, std::string_view floor) {
            if (!(home.bringer ? brought_together(home, names.living(thing_kind::surface, floor)) : same_patch))
                refer(home);
        };
        const auto add = [&](const row_place& place, std::string_view list, std::string_view row,
                             const loose_name& target) {
            const auto* home = names.home_for(target.kind, target.id);
            // Format 9 leaves an object in the list of the roofs when it goes, and a transfer without its building.
            if ((list == "roof" && home != nullptr && home->entry.kept) || (list == "transfer" && home == nullptr))
                return;
            if (!may_name(target, home))
                refuse_target(place, list, row, target);
            if (target.anchor.empty())
                refer(*home);
            else
                refer_record(*home, home->anchor == target.anchor,
                             canonical_decoded(canonical_object(target.anchor).at("surfaceId")));
        };
        // What a building or a model names has a row when somebody has it. Without one a reader says that it is
        // missing.
        const auto add_parts = [&](const standing_parts& parts) {
            for (const auto& name : parts.names) {
                const auto* home = names.living(name.kind, name.id);
                const auto& patch = name.patch;
                if (home == nullptr)
                    continue;
                if (!patch)
                    refer(*home);
                else
                    refer_record(*home, !home->anchor.empty() && is_patch(home->anchor, *patch), patch->surface);
            }
        };
        // Boxes and digests take a transform and an attachment only from the square of their owner.
        const auto fits_owner = [&](thing_list list, const loose_name& owner) {
            if (in_settings(pieces.settings, owner.kind, owner.id))
                return owner.kind == thing_kind::medium;
            const auto* home = names.own_row(owner.kind, owner.id);
            return home == nullptr ? list == thing_list::transform : home->entry.square == square.place;
        };
        for (std::size_t n = 0; n < thing_list_names.size(); ++n) {
            const auto list = static_cast<thing_list>(n);
            const auto rows = square.of(list);
            for (std::size_t at = 0; at < rows.size(); ++at) {
                const canonical_object row(rows[at]);
                if (list == thing_list::attachment && row.is_true("retired"))
                    continue;
                if (const auto owner = owner_of(list, row); owner && !fits_owner(list, *owner))
                    refuse_target(square.row_of(list, at), thing_list_names[n], rows[at], *owner);
                const auto place = square.row_of(list, at);
                if (list == thing_list::instance) {
                    const auto& parts = sources.buildings(index)[at];
                    for (const auto& light : parts.lights)
                        if (names.living(thing_kind::placement, light.owner) == nullptr)
                            refuse_target(place, thing_list_names[n], rows[at],
                                          {thing_kind::placement, quoted_text(light.owner)});
                    add_parts(parts);
                    continue;
                }
                if (const auto* parts = list == thing_list::placement ? sources.object(index, at) : nullptr)
                    add_parts(*parts);
                const auto add_name = [&](const loose_name& target) {
                    add(place, thing_list_names[n], rows[at], target);
                };
                loose_names(pieces.settings, add_name).walk_row(list, rows[at]);
            }
        }
        const auto patches = square.patches();
        for (std::size_t at = 0; at < patches.size(); ++at) {
            const auto place = square.patch_row(at);
            const auto add_name = [&](const loose_name& target) { add(place, "patch", patches[at], target); };
            loose_names(pieces.settings, add_name).walk_patch(patches[at]);
            const canonical_object key(canonical_object(patches[at]).at("key"));
            for (const auto* home : settings.of_floor(key.at("surfaceId")))
                refer(*home);
        }
    }
    for (const auto& plants : pieces.plants) {
        const auto homes = settings.of_layer(plants.layer);
        const auto layer = std::ranges::find(pieces.settings.layers(), plants.layer, &settings_layer::number);
        if (homes.empty() || layer == pieces.settings.layers().end())
            continue;
        std::optional<square_place> last;
        for (const auto& chunk : plants.piece.chunks) {
            const auto square = square_of_chunk(*layer, chunk);
            if (square == last)
                continue;
            last = square;
            for (const auto* home : homes)
                refer_from(square, *home);
        }
    }
    // Each name stands once for a square.
    std::ranges::sort(references, [](const name_entry& a, const name_entry& b) { return page_before(a, b); });
    const auto twice = std::ranges::unique(references, [](const name_entry& a, const name_entry& b) {
        return a.square == b.square && a.kind == b.kind && a.id == b.id;
    });
    references.resize(references.size() - twice.size());
    charged.keep(references.capacity() * sizeof(name_entry));
    return references;
}

} // namespace khaoz::worlddata::map
