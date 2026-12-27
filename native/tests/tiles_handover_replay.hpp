#pragma once

#include "tiles_world_replay.hpp"

namespace khaoz::worlddata::tiles::trace {

using replay_versions = std::vector<std::shared_ptr<const version>>;

/// Answers frozen queries on retained versions.
template <class Read, class Answer>
void replay_handover_versions(const tile_command& step, row_reader input, std::size_t minimum_world_bytes,
                              const Read& read, const Answer& answer, row_sink& sink) {
    test::product_document document;
    const auto count = input.count(minimum_world_bytes);
    std::array<replay_versions, 2> versions;
    for (auto& form : versions)
        form.reserve(count);
    for (std::size_t i = 0; i < count; ++i) {
        const auto worlds = publish_trace_pair(step, read(input), document);
        for (std::size_t form = 0; form < worlds.size(); ++form)
            versions.at(form).push_back(worlds.at(form).snapshot);
    }
    const auto actual = answer(versions.front(), input);
    CHECK(answer(versions.back(), input) == actual);
    sink.append(step, actual);
}

} // namespace khaoz::worlddata::tiles::trace
