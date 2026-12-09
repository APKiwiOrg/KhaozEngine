#pragma once

#include "frame_output_signature.hpp"

#include <stdexcept>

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

class recording_dependency_failure final : public std::logic_error {
  public:
    recording_dependency_failure(recording_slot reader_slot, frame_target input_target)
        : std::logic_error("A recording pass reads a target before its first writer"), slot(reader_slot),
          target(input_target) {}

    const recording_slot slot;
    const frame_target target;
};

template <typename Context> struct recording_pass {
    recording_slot slot;
    std::span<const frame_target> reads;
    std::span<const frame_target> writes;
    void (Context::*record)();
    bool enabled{true};
};

template <typename Context, size_t Count>
void record_slots(std::span<const recording_pass<Context>, Count> passes, Context& context) {
    using enum recording_slot;
    constexpr std::array order{frame_begin, before_opaque, opaque,        after_opaque, post_chain,
                               final_blit,  after_blit,    display_lines, after_lines};
    const auto visit = [&](const auto& use) {
        for (const auto slot : order)
            for (const auto& pass : passes)
                if (pass.slot == slot && pass.enabled)
                    use(pass);
    };

    std::array<bool, frame_target_count> written{};
    visit([&](const auto& pass) {
        for (const auto target : pass.reads)
            if (!written.at(static_cast<size_t>(target)))
                throw recording_dependency_failure{pass.slot, target};
        for (const auto target : pass.writes)
            written.at(static_cast<size_t>(target)) = true;
    });
    visit([&](const auto& pass) { (context.*pass.record)(); });
}

} // namespace khaoz::render
