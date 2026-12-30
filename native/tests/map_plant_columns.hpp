#pragma once

#include "map_ground_trace.hpp"
#include "worlddata/map/scene_plant_chunk.hpp"

#include <array>
#include <cstdint>
#include <string>
#include <string_view>

/// The words that the managed traces digest for one chunk, MapPlantInstanceTraceTests.Write and DescribeWork.
namespace map_plant_columns {

inline std::string column_digest(khaoz::worlddata::map::plant_status status,
                                 const khaoz::worlddata::map::plant_columns& columns) {
    map_ground_tests::words words;
    words.add(static_cast<std::uint8_t>(status));
    words.add(columns.xs.size());
    words.add(columns.models.size());
    const auto text = [&](std::string_view value) {
        words.add(value.size());
        words.text(value);
    };
    for (const auto& model : columns.models)
        text(model);
    words.add(columns.supports.size());
    for (const auto& support : columns.supports)
        text(support);
    for (std::size_t i = 0; i < columns.xs.size(); ++i) {
        words.add(columns.xs[i]);
        words.add(columns.zs[i]);
        text(columns.supports[static_cast<std::size_t>(columns.support_indices[i])]);
        words.add(columns.model_indices[i]);
        words.add(columns.positions[i]);
        for (const auto& matrix_row : columns.transforms[i].rows)
            for (const auto item : matrix_row)
                words.add(item);
        words.add(columns.ranks[i]);
    }
    return words.digest();
}

inline std::string work_text(const khaoz::worlddata::map::plant_work& work) {
    const std::array measured{work.candidates,      work.samples,         work.prepare_scopes,  work.faces,
                              work.rule_candidates, work.mask_candidates, work.surface_queries, work.retained_bytes};
    std::string result;
    for (const auto count : measured) {
        if (!result.empty())
            result.push_back(',');
        result.append(std::to_string(count));
    }
    return result;
}

} // namespace map_plant_columns
