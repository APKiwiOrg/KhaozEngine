#include "folder_root.hpp"

#include "folder_refusal.hpp"
#include "folder_row_form.hpp"
#include "map_json.hpp"

#include <array>
#include <memory>
#include <string>
#include <string_view>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

/// An object without some of its members, open at its end for more.
std::string open_without(std::string_view text, std::span<const std::string_view> left_out) {
    std::string open("{");
    const canonical_object object(text);
    for (const auto& member : object.members())
        if (!names_contain(left_out, member.name))
            open.append(open.size() == 1 ? "\"" : ",\"").append(member.name).append("\":").append(member.value);
    return open;
}

std::string foliage_text(std::string_view foliage) {
    constexpr std::array<std::string_view, 1> layers{"layers"};
    constexpr std::array<std::string_view, 4> own{"number", "firstX", "firstZ", "ownerSupports"};
    auto text = open_without(foliage, layers).append(R"(,"layers":[)");
    bool first = true;
    for (const auto layer : canonical_elements(canonical_object(foliage).at("layers"))) {
        text.append(first ? "" : ",").append(open_without(layer, own));
        text.append(R"(,"exceptionMasks":[],"ownerSupports":)");
        text.append(canonical_object(layer).find("ownerSupports").value_or("[]")).append(R"(,"chunks":[]})");
        first = false;
    }
    return text.append("]}");
}

/// The floors with the digest that format 9 demands of each. It is over all patches of a floor, and nobody knows them
/// here.
std::string floors_text(std::string_view floors) {
    std::string text("[");
    for (const auto floor : canonical_elements(floors))
        text.append(text.size() == 1 ? "" : ",").append(open_without(floor, {})).append(R"(,"semanticSha256":""})");
    return text.append("]");
}

std::string root_text(const canonical_object& settings) {
    constexpr std::array<std::string_view, 8> special{
        "formatVersion", "squareMetres", "regionSquares", "surfaces", "water", "foliage", "prefabs", "buildingIntent"};
    std::string text(R"({"formatVersion":9)");
    for (const auto& member : settings.members())
        if (!names_contain(special, member.name))
            text.append(",\"").append(member.name).append("\":").append(member.value);
    if (const auto floors = settings.find("surfaces"))
        text.append(R"(,"surfaces":)").append(floors_text(*floors));
    // A square of the grid in which products are cut has 16 metres when the folder does not say anything else.
    if (!settings.find("tileSize"))
        text.append(R"(,"tileSize":16)");
    if (const auto water = settings.find("water"))
        text.append(R"(,"water":)").append(open_without(*water, {})).append(R"(,"bodies":[]})");
    if (const auto prefabs = settings.find("prefabs"))
        text.append(R"(,"prefabs":)")
            .append(open_without(*prefabs, {}))
            .append(R"(,"instances":[],"transfers":[],"attachments":[]})");
    if (const auto intent = settings.find("buildingIntent"))
        text.append(R"(,"buildingIntent":)")
            .append(open_without(*intent, {}))
            .append(R"(,"roofLinks":[],"roofGroups":[],"lights":[],"markers":[],"roofs":[],"storeys":[]})");
    if (const auto foliage = settings.find("foliage"))
        text.append(R"(,"foliage":)").append(foliage_text(*foliage));
    return text.append("}");
}

/// The kernel counts the samples of a raster from 0, so the plants of any other raster would stand in the wrong place.
void refuse_grown_rasters(const folder_settings& settings) {
    for (const auto& layer : settings.layers()) {
        const canonical_object row(layer.row);
        for (const std::string_view member : {"firstX", "firstZ"}) {
            const auto first = canonical_int64(row.at(member));
            if (first == 0)
                continue;
            folder_failure answer{folder_fault::raster_start, {folder_kind::settings}};
            answer.number = first;
            answer.names = std::make_shared<const failure_names>(
                failure_names{{"plantLayer", canonical_decoded(layer.id)}, {{"member", std::string(member)}}});
            throw folder_refused(std::move(answer));
        }
    }
}

} // namespace

std::shared_ptr<const map_root> root_of_settings(const folder_settings& settings, folder_budget& budget) {
    refuse_grown_rasters(settings);
    budget_scope charged(budget);
    // The text is built once, and the reader keeps it beside the values.
    const auto bytes = row_form::typed_bytes(settings.retained_bytes());
    if (!budget.charge(bytes))
        throw folder_refused({folder_fault::over_budget, {folder_kind::settings}});
    auto read = read_map_root(root_text(settings.members()));
    if (const auto* refused = std::get_if<refusal>(&read))
        throw folder_refused(
            {refused->reason == refusal_reason::out_of_memory ? folder_fault::out_of_memory : folder_fault::malformed,
             {folder_kind::settings}});
    charged.keep(bytes);
    return std::get<std::shared_ptr<const map_root>>(std::move(read));
}

} // namespace khaoz::worlddata::map
