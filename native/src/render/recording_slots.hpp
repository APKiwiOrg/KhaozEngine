#pragma once

#include "frame_output_signature.hpp"

#include <algorithm>
#include <stdexcept>
#include <variant>
#include <vector>

namespace khaoz::render {

enum class recording_slot : uint8_t {
    frame_begin,
    before_opaque,
    opaque,
    after_opaque,
    post_chain,
    final_blit,
    after_blit,
    display_lines,
    after_lines
};

using recording_target = std::variant<frame_target, std::string_view>;

struct pass_access {
    std::span<const recording_target> reads{};
    std::span<const recording_target> writes{};
    bool active{true};
};

struct recording_step {
    recording_slot slot;
    pass_access access;
};

class recording_dependency_failure final : public std::logic_error {
  public:
    recording_dependency_failure(recording_slot reader_slot, recording_target input_target)
        : std::logic_error("A recording pass reads a target before its first writer"), slot(reader_slot),
          target(input_target) {}

    const recording_slot slot;
    const recording_target target;
};

template <typename Prepare, typename AfterPrepare, typename Record>
void record_slots(std::span<const recording_step> steps, const Prepare& prepare, const AfterPrepare& after_prepare,
                  const Record& record) {
    using enum recording_slot;
    constexpr std::array slots{frame_begin, before_opaque, opaque,        after_opaque, post_chain,
                               final_blit,  after_blit,    display_lines, after_lines};
    std::vector<size_t> order;
    order.reserve(steps.size());
    std::vector<recording_target> written;
    for (const auto slot : slots) {
        for (size_t index = 0; index < steps.size(); ++index) {
            const auto& step = steps[index];
            if (step.slot != slot || !step.access.active)
                continue;
            for (const auto target : step.access.reads)
                if (std::ranges::find(written, target) == written.end())
                    throw recording_dependency_failure{slot, target};
            written.insert(written.end(), step.access.writes.begin(), step.access.writes.end());
            order.push_back(index);
        }
    }
    for (const auto index : order)
        prepare(index);
    after_prepare();
    for (const auto index : order)
        record(index);
}

} // namespace khaoz::render
