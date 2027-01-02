#include "folder_ground_weight.hpp"

#include "canonical_text.hpp"
#include "folder_paint_homes.hpp"

#include <algorithm>
#include <cstddef>
#include <map>
#include <vector>

namespace khaoz::worlddata::map {

heaviest_floor find_heaviest_floor(std::span<const std::string_view> patches,
                                   std::span<const std::string_view> floors) {
    struct weight {
        std::uint64_t own = 0;
        std::uint64_t paint = 0;
    };
    std::map<std::string_view, std::string_view> painted;
    for (const auto text : floors) {
        const canonical_object row(text);
        if (const auto floor = painted_floor_in(row); !floor.empty())
            painted.emplace(row.at("id"), floor);
    }
    std::map<std::string_view, weight> weights;
    for (const auto patch : patches)
        weights[canonical_object(canonical_object(patch).at("key")).at("surfaceId")].own += patch.size();

    // Each step shortens what is left of the chain, so a long one and a circle end.
    std::map<std::string_view, std::string_view> ends;
    const auto end_of = [&](std::string_view floor) {
        std::vector<std::string_view> way;
        while (!ends.contains(floor)) {
            const auto next = painted.find(floor);
            ends.emplace(floor, floor);
            way.push_back(floor);
            if (next == painted.end())
                break;
            floor = next->second;
        }
        const auto end = ends.at(floor);
        for (const auto passed : way)
            ends[passed] = end;
        return end;
    };
    std::map<std::string_view, weight> whole;
    for (const auto& [floor, bytes] : weights)
        if (const auto end = end_of(floor); end == floor)
            whole[end].own += bytes.own;
        else
            whole[end].paint += bytes.own;
    const auto most = std::ranges::max_element(
        whole, {}, [](const auto& entry) { return entry.second.own + entry.second.paint; });
    return {canonical_decoded(most->first), most->second.own, most->second.paint};
}

} // namespace khaoz::worlddata::map
