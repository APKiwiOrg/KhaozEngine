#pragma once

#include "tiles_world_replay.hpp"

namespace khaoz::worlddata::tiles::trace {

using replay_versions = std::vector<std::shared_ptr<const version>>;

/// Answers frozen queries on retained versions.
template <class Read, class Answer>
void replay_handover_versions(const tile_command& step, row_reader input, std::size_t minimum_world_bytes,
                              const Read& read, const Answer& answer, row_sink& sink) {
    const auto count = input.count(minimum_world_bytes);
    replay_versions versions;
    versions.reserve(count);
    for (std::size_t i = 0; i < count; ++i) {
        test::product_document document;
        versions.push_back(publish_trace_world(step, read(input), document).snapshot);
    }
    sink.append(step, answer(versions, input));
}

} // namespace khaoz::worlddata::tiles::trace
