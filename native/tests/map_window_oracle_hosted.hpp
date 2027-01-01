#pragma once

#include "map_trace_environment.hpp"
#include "map_window_oracle.hpp"

#include <doctest/doctest.h>

#include <cstdint>
#include <optional>
#include <string>

namespace map_window_oracle {

inline bool hosted_sweep() { return map_trace::environment("KE_MAP_WINDOW_ORACLE_HOSTED") == "1"; }

class hosted_seed_report {
  public:
    void observe(const comparison& answer) {
        if (enabled_ && !first_mismatch_ && answer.result != outcome::equal &&
            answer.result != outcome::paint_outside && answer.result != outcome::whole_refusal)
            first_mismatch_ = answer.description;
    }

    void report(std::uint32_t seed) const {
        if (enabled_)
            CHECK_MESSAGE(!first_mismatch_, "Unequal seed " << seed << ": " << first_mismatch_.value_or(""));
    }

  private:
    bool enabled_{hosted_sweep()};
    std::optional<std::string> first_mismatch_;
};

} // namespace map_window_oracle
