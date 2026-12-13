#pragma once

#include "manifest_input.hpp"
#include "manifest_text.hpp"

#include <vector>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::tiles {
struct manifest;

struct clearance_rule {
    nullable_manifest_text name = std::string{};
    std::optional<manifest_text_rows> subject_tags = manifest_text_rows{};
    std::optional<manifest_text_rows> obstacle_tags = manifest_text_rows{};
    float tolerance = 0;
};

struct manifest_clearance {
    nullable_manifest_text mesh_root = std::string{};
    float cell_size = 0.1F;
    nullable_manifest_text waiver_tag;
    std::optional<std::vector<std::optional<clearance_rule>>> rules = std::vector<std::optional<clearance_rule>>{};
};

[[nodiscard]] bool validate_clearance(const fp::FpScope&, const manifest& value, manifest_input input,
                                      refusal_detail& refusal);

} // namespace khaoz::worlddata::tiles
