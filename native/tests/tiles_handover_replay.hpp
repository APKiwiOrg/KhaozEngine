#pragma once

#include "tiles_patch_product_fixture.hpp"
#include "tiles_world_replay.hpp"

namespace khaoz::worlddata::tiles::trace {

using replay_versions = std::vector<std::shared_ptr<const version>>;

/// Runs the same frozen questions through both hand-over shapes, with the patch for incompatible worlds.
template <class Read, class Answer>
void replay_handover_versions(const tile_command& step, row_reader input, std::size_t minimum_world_bytes,
                              const Read& read, const Answer& answer, row_sink& sink) {
    test::legacy_product_document document;
    const auto count = input.count(minimum_world_bytes);
    std::array<replay_versions, 2> versions;
    for (auto& mode : versions)
        mode.reserve(count);
    bool has_handover = false;
    for (std::size_t i = 0; i < count; ++i) {
        const auto authored = read(input);
        const auto twins = prepare_trace_twins(step, authored, document);
        has_handover = has_handover || twins.front() != twins.back();
        for (std::size_t form = 0; form < twins.size(); ++form)
            versions.at(form).push_back(twins.at(form));
    }
    const auto expected = answer(versions.front(), input);
    if (has_handover)
        for (const auto& mode : std::span(versions).subspan(1))
            CHECK(answer(mode, input) == expected);
    sink.append(step, expected);
}

} // namespace khaoz::worlddata::tiles::trace
