#pragma once

#include "tiles_patch_product_fixture.hpp"
#include "tiles_world_replay.hpp"

namespace khaoz::worlddata::tiles::trace {

using replay_versions = std::vector<std::shared_ptr<const version>>;

/// Runs the same frozen questions through the patch and both ways of handing the worlds over.
template <class Read, class Answer>
void replay_handover_versions(const tile_command& step, row_reader input, std::size_t minimum_world_bytes,
                              const Read& read, const Answer& answer, row_sink& sink) {
    test::legacy_product_document document;
    const auto count = input.count(minimum_world_bytes);
    std::array<replay_versions, 3> versions;
    for (auto& mode : versions)
        mode.reserve(count);
    bool has_handover = false;
    for (std::size_t i = 0; i < count; ++i) {
        const auto authored = read(input);
        const auto patch = document.publish(authored).snapshot;
        const auto handed = prepare_trace_twins(step, authored, *patch);
        versions.front().push_back(patch);
        for (std::size_t trial = 0; trial < handed.size(); ++trial) {
            has_handover = has_handover || handed.at(trial) != nullptr;
            versions.at(trial + 1).push_back(handed.at(trial) ? handed.at(trial) : patch);
        }
    }
    const auto expected = answer(versions.front(), input);
    if (has_handover)
        for (const auto& mode : std::span(versions).subspan(1))
            CHECK(answer(mode, input) == expected);
    sink.append(step, expected);
}

} // namespace khaoz::worlddata::tiles::trace
