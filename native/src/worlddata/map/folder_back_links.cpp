#include "folder_back_links.hpp"

#include "building_intent.hpp"
#include "folder_homes.hpp"
#include "folder_page_sources.hpp"
#include "folder_pages.hpp"
#include "normal_form.hpp"
#include "scene_capture_checks.hpp"

#include <algorithm>
#include <array>
#include <exception>
#include <optional>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

std::optional<thing_kind> back_kind(std::string_view kind) {
    constexpr std::array resource_kinds{std::pair{std::string_view("Light"), thing_kind::light},
                                        std::pair{std::string_view("Placement"), thing_kind::placement},
                                        std::pair{std::string_view("Record"), thing_kind::record},
                                        std::pair{std::string_view("RoofGroup"), thing_kind::roof_group},
                                        std::pair{std::string_view("RoofLink"), thing_kind::roof_link},
                                        std::pair{std::string_view("Surface"), thing_kind::surface}};
    const auto found = std::ranges::find(resource_kinds, kind, &decltype(resource_kinds)::value_type::first);
    return found == resource_kinds.end() ? std::nullopt : std::optional(found->second);
}

bool adds_reverse(thing_kind kind) noexcept {
    return kind == thing_kind::roof_link || kind == thing_kind::roof_group || kind == thing_kind::light ||
           kind == thing_kind::surface;
}

int link_name_order(thing_kind first_kind, std::string_view first_id, thing_kind second_kind,
                    std::string_view second_id) {
    if (first_kind != second_kind)
        return first_kind < second_kind ? -1 : 1;
    return canonical_order(first_id, second_id);
}

} // namespace

bool can_link_back(back_kinds link) noexcept {
    switch (link.source) {
    case thing_kind::roof_link:
        return link.target == thing_kind::placement || link.target == thing_kind::record ||
               link.target == thing_kind::roof_group;
    case thing_kind::roof_group:
        return link.target == thing_kind::record;
    case thing_kind::instance:
    case thing_kind::light:
        return link.target == thing_kind::placement;
    case thing_kind::surface:
        return link.target == thing_kind::surface || link.target == thing_kind::record;
    default:
        return false;
    }
}

bool page_before(const back_entry& a, const back_entry& b) {
    if (a.square != b.square)
        return place_order(a.square, b.square) < 0;
    if (const auto order = link_name_order(a.target_kind, a.target_id, b.target_kind, b.target_id); order != 0)
        return order < 0;
    if (const auto order = link_name_order(a.source_kind, a.source_id, b.source_kind, b.source_id); order != 0)
        return order < 0;
    return place_order(a.source_square, b.source_square) < 0;
}

struct folder_back_links::dependencies {
    folder_back_links& links;
    resource_key source;
    square_place home;
    std::exception_ptr allocation{};

    static void visit(void* context, scene_dependency_key target) noexcept {
        auto& state = *static_cast<dependencies*>(context);
        if (state.allocation)
            return;
        if (const auto kind = back_kind(target.kind); kind && can_link_back({state.source.kind, *kind})) {
            try {
                state.links.dependencies_.push_back({{*kind, state.links.keep(target.id)}, state.source, state.home});
            } catch (...) {
                state.allocation = std::current_exception();
            }
        }
    }
};

std::string_view folder_back_links::keep(std::string_view text) {
    if (const auto found = texts_.find(text); found != texts_.end())
        return *found;
    return *texts_.emplace(text).first;
}

std::string_view folder_back_links::quoted(std::string_view text) {
    const auto size = 6 * text.size() + 2;
    const budget_room room(budget_, 2 * (size + 1));
    std::string encoded;
    encoded.reserve(size);
    form_writer(scope_, encoded, member_order::written).text(text);
    return keep(encoded);
}

void folder_back_links::add_source(const prefab_child& child, resource_key key, square_place home) {
    key.id = keep(key.id);
    dependencies visit{*this, key, home};
    const auto result = scene_dependencies(child, {&visit, dependencies::visit});
    if (visit.allocation)
        std::rethrow_exception(visit.allocation);
    if (result)
        reject(*result);
}

void folder_back_links::add_grouped(const prefab_child& child, square_place home) {
    const auto kind = back_kind(child.key.kind);
    if (kind && adds_reverse(*kind))
        add_source(child, {*kind, child.key.key}, home);
}

void folder_back_links::add_standalone(const square_pieces& square, const row_form& form) {
    const auto add = [&](thing_list list, thing_kind kind, std::string_view name, auto member) {
        const auto rows = square.of(list);
        const typed_rows<building_intent_block> typed(form, square, list, budget_);
        if (!typed)
            return;
        const auto& annotations = typed->data().*member;
        for (std::size_t index = 0; index < rows.size(); ++index) {
            const auto& annotation = annotations[index];
            const budget_room room(budget_, row_form::typed_bytes(rows[index].size()));
            const prefab_child child{{name, annotation.id}, annotation, {{0, 0, 0}, 0, 1}, {}, name};
            add_source(child, {kind, annotation.id}, square.place);
        }
    };
    add(thing_list::light, thing_kind::light, "Light", &building_intent_records::lights);
    add(thing_list::roof_group, thing_kind::roof_group, "RoofGroup", &building_intent_records::roof_groups);
    add(thing_list::roof_link, thing_kind::roof_link, "RoofLink", &building_intent_records::roof_links);
}

void folder_back_links::add_roofs(std::string_view id, square_place home, std::span<const prefab_reference> roofs) {
    for (const auto& roof : roofs)
        if (roof.scope == "World" && roof.kind == "Placement")
            dependencies_.push_back({{thing_kind::placement, keep(roof.id)}, {thing_kind::instance, keep(id)}, home});
}

const id_entry* name_table::find_owned(thing_kind kind, std::string_view id) const {
    const auto* row = home_for(kind, id);
    if (row == nullptr || row->entry.kept)
        return nullptr;
    return row->from_building || kind == thing_kind::placement || kind == thing_kind::roof_group ? &row->entry
                                                                                                 : nullptr;
}

std::span<const back_entry> folder_back_links::finish(const name_table& names) {
    for (const auto& edge : dependencies_) {
        const auto* target = names.find_owned(edge.target.kind, quoted(edge.target.id));
        if (target == nullptr || target->square == edge.home)
            continue;
        links_.push_back(
            {target->square, edge.home, edge.target.kind, edge.source.kind, target->id, quoted(edge.source.id)});
    }
    std::ranges::sort(links_, [](const back_entry& a, const back_entry& b) { return page_before(a, b); });
    const auto same = [](const back_entry& a, const back_entry& b) { return !page_before(a, b) && !page_before(b, a); };
    links_.erase(std::ranges::unique(links_, same).begin(), links_.end());
    return links_;
}

} // namespace khaoz::worlddata::map
