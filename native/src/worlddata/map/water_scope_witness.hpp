#pragma once

#include "scene_acquisition_admission.hpp"
#include "scene_witness.hpp"

#include <set>

namespace khaoz::worlddata::map {

struct water_scope_witnesses {
    scene_witness requested;
    scene_witness acquired;
};

[[nodiscard]] std::uint64_t water_scope_witness_bytes(const scene_witness& value) noexcept;

class water_scope_witness_inventory {
  public:
    void record(scene_witness witness, scene_acquisition_admission::workspace& workspace);
    void cell(std::string id, scene_acquisition_admission::workspace& workspace);
    [[nodiscard]] water_scope_witnesses finish(const fp::FpScope& scope, const scene_witness& parent,
                                               std::string_view policy, bool complete,
                                               scene_acquisition_admission::workspace* workspace = nullptr) const;

  private:
    using keys = std::set<scene_resource_identity, scene_identity_less>;
    using first_seen = std::vector<const scene_resource_identity*>;

    static void insert(keys& target, scene_resource_identity row, scene_acquisition_admission::workspace& workspace,
                       first_seen* order = nullptr);
    [[nodiscard]] std::string scope_digest(const fp::FpScope& scope, std::string_view policy) const;

    keys required_, present_, empty_, unavailable_;
    first_seen empty_order_, unavailable_order_;
    std::vector<std::string> scopes_, cells_;
};

} // namespace khaoz::worlddata::map
