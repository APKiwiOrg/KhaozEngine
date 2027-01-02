#include "folder_convert_rows.hpp"
#include "folder_links.hpp"
#include "folder_paint_homes.hpp"

#include "../json/js_escape.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <optional>
#include <string>

namespace khaoz::worlddata::map::conversion {

void rows::assign_floor(const floor_row& floor, square_place square) {
    floors_.emplace(floor.id, square);
    add_home(R"("Surface")", floor.quoted_id, square);
    put(thing_list::surface, omit(floor.text, std::array<std::string_view, 1>{"semanticSha256"}), square);
}

std::optional<square_place> rows::first_patch_square(std::string_view floor) const {
    const auto first = std::ranges::lower_bound(
        patches_, floor, ordinal_less{}, [](const patch_row& patch) { return std::string_view(patch.key.surface_id); });
    return first != patches_.end() && first->key.surface_id == floor ? std::optional(slot_square(first->key.view()))
                                                                     : std::nullopt;
}

square_place rows::room_square(const floor_row& floor) const {
    const canonical_object indoor(field(floor.text, "indoorSpan"));
    const auto parent = indoor.find("parentSpace");
    if (!parent || *parent == "null")
        refuse(convert_fault::missing_target, "surface", floor.id);
    const canonical_object room(*parent);
    const auto anchor = room.find("anchor");
    auto found = patches_.end();
    if (anchor && *anchor != "null") {
        std::string surface;
        const auto key = key_from(*anchor, surface);
        found = std::ranges::lower_bound(patches_, key, surface_detail::key_less{},
                                         [](const patch_row& patch) { return patch.key.view(); });
        if (found != patches_.end() && found->key.view() != key)
            found = patches_.end();
    }
    if (found == patches_.end())
        refuse_target(convert_fault::missing_target, {"surface", floor.id}, {"Record", room.at("id")});
    return patch_square(found->key.view());
}

void rows::place_paint(std::pmr::vector<floor_row> paint) {
    std::ranges::sort(paint, ordinal_less{}, &floor_row::id);
    std::pmr::deque<std::string> names(&memory);
    std::pmr::vector<painted_lead> leads(&memory);
    for (const auto& floor : paint)
        leads.push_back(
            {floor.id, names.emplace_back(canonical_decoded(painted_floor_in(canonical_object(floor.text))))});

    const auto square_of_floor = [&](const painted_lead& lead) -> std::optional<square_place> {
        if (const auto own = floors_.find(lead.floor); own != floors_.end())
            return own->second;
        if (frames_.contains(lead.floor))
            return std::nullopt;
        std::string quoted("\"");
        json::append_escaped(quoted, lead.floor);
        quoted.push_back('"');
        // A building that is gone only keeps its names. When format 9 refuses the map, nobody knows who lives.
        const bool lives = links_ == nullptr || links_->refused != nullptr ||
                           links_->homes.contains(link_name{check_kind::surface, lead.floor});
        if (const auto brought = lives ? find_home({R"("Surface")", quoted}) : std::nullopt)
            return brought;
        refuse_target(convert_fault::missing_target, {"surface", lead.paint}, {"Surface", quoted});
    };
    const auto square_of_span = [&](const painted_lead& lead) -> std::optional<square_place> {
        const auto& floor = paint[static_cast<std::size_t>(&lead - leads.data())];
        const auto span = canonical_object(floor.text).find("indoorSpan");
        if (!span || *span == "null")
            return std::nullopt;
        const auto first = first_patch_square(floor.id);
        return first ? first : room_square(floor);
    };
    const auto homes = paint_homes(leads, {square_of_floor, square_of_span}, &memory);
    for (std::size_t at = 0; at < paint.size(); ++at)
        if (const auto& home = homes[at])
            assign_floor(paint[at], *home);
}

} // namespace khaoz::worlddata::map::conversion
