#pragma once

#include "map_trace_environment.hpp"
#include "map_window_oracle_findings.hpp"

#include <doctest/doctest.h>

#include <cstdint>
#include <optional>
#include <string>

namespace map_window_oracle {

inline bool hosted_sweep() { return map_trace::environment("KE_MAP_WINDOW_ORACLE_HOSTED") == "1"; }

class hosted_seed_report {
  public:
    void observe(const comparison& answer, const scene_scope& scope) {
        const auto kind = finding_of(answer, scope);
        if (enabled_ && !first_mismatch_ && kind && !accepted(*kind))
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
