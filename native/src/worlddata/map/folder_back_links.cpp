#include "folder_back_links.hpp"

#include "building_intent.hpp"
#include "folder_child_links.hpp"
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

/// What format 9 follows back.
constexpr std::array followed{
    back_kinds{thing_kind::roof_link, thing_kind::placement},  back_kinds{thing_kind::roof_link, thing_kind::record},
    back_kinds{thing_kind::roof_link, thing_kind::roof_group}, back_kinds{thing_kind::roof_group, thing_kind::record},
    back_kinds{thing_kind::instance, thing_kind::placement},   back_kinds{thing_kind::light, thing_kind::placement},
    back_kinds{thing_kind::surface, thing_kind::surface},      back_kinds{thing_kind::surface, thing_kind::record}};
constexpr std::array painting{back_kinds{thing_kind::instance, thing_kind::surface},
                              back_kinds{thing_kind::placement, thing_kind::surface}};

bool has_kind(std::span<const back_kinds> links, back_kinds link) noexcept {
    return std::ranges::any_of(links,
                               [&](back_kinds row) { return row.source == link.source && row.target == link.target; });
}

int link_name_order(thing_kind first_kind, std::string_view first_id, thing_kind second_kind,
                    std::string_view second_id) {
    if (first_kind != second_kind)
        return first_kind < second_kind ? -1 : 1;
    return canonical_order(first_id, second_id);
}

} // namespace

bool can_link_back(back_kinds link) noexcept { return has_kind(followed, link) || has_kind(painting, link); }

bool page_before(const back_entry& a, const back_entry& b) {
    if (a.square != b.square)
        return place_order(a.square, b.square) < 0;
    if (const auto order = link_name_order(a.target_kind, a.target_id, b.target_kind, b.target_id); order != 0)
        return order < 0;
    if (const auto order = link_name_order(a.source_kind, a.source_id, b.source_kind, b.source_id); order != 0)
        return order < 0;
    return place_order(a.source_square, b.source_square) < 0;
}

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
    each_child_link(child, [&](const child_link& link) {
        if (has_kind(followed, {key.kind, link.kind}))
            dependencies_.push_back({{link.kind, keep(link.id)}, key, home});
    });
}

void folder_back_links::add_grouped(const prefab_child& child, square_place home) {
    const auto kind = kind_of_child(child.key.kind);
    if (std::ranges::find(followed, kind, &back_kinds::source) != followed.end())
        add_source(child, {kind, child.key.key}, home);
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

void folder_back_links::add_paint(thing_kind kind, std::string_view owner, square_place home, std::string_view target) {
    dependencies_.push_back({{thing_kind::surface, keep(target)}, {kind, keep(owner)}, home, true});
}

const id_entry* name_table::find_owned(thing_kind kind, std::string_view id) const {
    const auto* row = home_for(kind, id);
    if (row == nullptr || row->entry.kept)
        return nullptr;
    return row->bringer || kind == thing_kind::placement || kind == thing_kind::roof_group ? &row->entry : nullptr;
}

std::span<const back_entry> folder_back_links::finish(const name_table& names) {
    for (const auto& edge : dependencies_) {
        const auto* target = [&]() -> const id_entry* {
            const auto id = quoted(edge.target.id);
            if (!edge.paint)
                return names.find_owned(edge.target.kind, id);
            const auto* floor = names.home_for(thing_kind::surface, id);
            return floor != nullptr && !floor->entry.kept ? &floor->entry : nullptr;
        }();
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
