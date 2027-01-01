#include "folder_link_texts.hpp"

#include "canonical_text.hpp"
#include "folder_convert_rows.hpp"
#include "folder_row_form.hpp"
#include "map_root.hpp"

#include <array>
#include <optional>
#include <string>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using target_visitor = std::function<void(link_name target)>;

/// The members that hold a name alone.
constexpr std::array<std::pair<std::string_view, check_kind>, 6> named_members{
    {{"surfaceId", check_kind::surface},
     {"paintTargetSurfaceId", check_kind::surface},
     {"spaceId", check_kind::record},
     {"storeyId", check_kind::storey},
     {"instanceId", check_kind::instance},
     {"placementId", check_kind::placement}}};

void visit_names(std::string_view text, const target_visitor& visit) {
    if (text.starts_with('[')) {
        for (const auto item : canonical_items(text))
            visit_names(item, visit);
        return;
    }
    if (!text.starts_with('{'))
        return;
    const canonical_object object(text);
    const auto name = [&](check_kind kind, std::string_view quoted) {
        if (quoted.starts_with('"'))
            visit({kind, canonical_decoded(quoted)});
    };
    const auto by_kind = [&](std::string_view kind, std::string_view quoted) {
        if (const auto known = scene_kind(canonical_inside(kind)))
            name(*known, quoted);
    };
    const auto kind = object.find("kind");
    if (const auto id = object.find("id"); id && kind && object.find("scope"))
        by_kind(*kind, *id);
    if (const auto owner = object.find("ownerId"); owner && kind)
        by_kind(*kind, *owner);
    if (const auto id = object.find("worldId"))
        if (const auto child = object.find("localChild"))
            by_kind(canonical_object(*child).at("kind"), *id);
    for (const auto& member : object.members()) {
        const auto known = std::ranges::find(named_members, member.name, &decltype(named_members)::value_type::first);
        if (known != named_members.end())
            name(known->second, member.value);
        // A room has its id beside its anchor.
        if (member.name == "parentSpace" && member.value.starts_with('{'))
            name(check_kind::record, canonical_object(member.value).find("id").value_or("null"));
        visit_names(member.value, visit);
    }
}

} // namespace

void visit_text_names(const fp::FpScope& scope, const map_root& root, folder_budget& budget,
                      const std::function<void(link_name holder, link_name target)>& visit) {
    // One text at a time, and only as long as its names are read.
    const auto with = [&](std::string_view member, const auto& read) {
        const auto found = root.member(member);
        if (!found || found->kind() == json_kind::null)
            return;
        const budget_room room(budget, row_form::typed_bytes(static_cast<std::size_t>(found->compact_size())));
        const auto* block = root.converter_block(member);
        const auto text = block == nullptr ? conversion::typed_member(scope, root, member)
                                           : conversion::text_of(scope, [&](form_writer& out) { block->write(out); });
        read(std::string_view(text));
    };
    const auto look = [&](thing_list list, std::string_view row, std::string_view layer = {}) {
        const auto holder = name_of_row(list, canonical_object(row), layer);
        visit_names(row, [&](link_name target) { visit({*kind_of_list(list), holder}, target); });
    };
    const auto each = [&](std::string_view text, std::string_view member, thing_list list) {
        for (const auto row : canonical_items(canonical_object(text).find(member).value_or("[]")))
            if (list != thing_list::attachment || !canonical_object(row).is_true("retired"))
                look(list, row);
    };
    with("prefabs", [&](std::string_view prefabs) {
        each(prefabs, "transfers", thing_list::transfer);
        each(prefabs, "attachments", thing_list::attachment);
    });
    with("buildingIntent", [&](std::string_view intent) {
        each(intent, "roofs", thing_list::roof);
        each(intent, "storeys", thing_list::storey);
    });
    with("nativeResourceTransforms", [&](std::string_view transforms) {
        for (const auto row : canonical_items(transforms))
            look(thing_list::transform, row);
    });
    with("surfaces", [&](std::string_view floors) {
        for (const auto row : canonical_items(floors))
            look(thing_list::surface, row);
    });
    with("foliage", [&](std::string_view foliage) {
        for (const auto text : canonical_items(canonical_object(foliage).find("layers").value_or("[]"))) {
            const canonical_object layer(text);
            const auto id = canonical_decoded(layer.at("id"));
            for (const auto& member : layer.members())
                if (member.name == "exceptionMasks" || member.name == "ownerSupports")
                    for (const auto row : canonical_items(member.value))
                        look(member.name == "exceptionMasks" ? thing_list::plant_mask : thing_list::plant_owner, row,
                             id);
                else
                    visit_names(member.value, [&](link_name target) { visit({check_kind::plant_layer, id}, target); });
        }
    });
}

} // namespace khaoz::worlddata::map
