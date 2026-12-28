#pragma once

#include "effective_children.hpp"
#include "effective_source_input.hpp"

#include <deque>

namespace khaoz::worlddata::map {

struct effective_patch_storage;
struct water_body;
class effective_context;
using effective_context_result = std::variant<std::shared_ptr<const effective_context>, refusal>;

class effective_context {
  public:
    [[nodiscard]] effective_source_input source() const noexcept {
        return {surfaces_, patches_, record_poses_, digest_, source_storeys_};
    }
    [[nodiscard]] std::span<const prefab_storey> storeys() const noexcept { return storeys_; }
    [[nodiscard]] std::span<const water_body* const> water_sources() const noexcept { return water_; }
    [[nodiscard]] const effective_enumeration& enumeration() const noexcept { return *enumeration_; }

  private:
    friend effective_context_result build_effective_context(std::shared_ptr<const effective_enumeration>) noexcept;
    friend struct effective_context_draft;
    std::shared_ptr<const effective_enumeration> enumeration_;
    std::shared_ptr<const effective_patch_storage> geometry_;
    std::deque<prefab_surface> native_surfaces_;
    std::deque<std::string> surface_hashes_;
    std::vector<effective_surface> surfaces_;
    std::vector<effective_patch_input> patches_;
    std::vector<effective_record_pose> record_poses_;
    std::vector<prefab_storey> storeys_;
    std::vector<space_storey> source_storeys_;
    std::vector<const water_body*> water_;
    std::string digest_;
};

/// Installs the full enumeration over its retained authored selection.
[[nodiscard]] effective_context_result
build_effective_context(std::shared_ptr<const effective_enumeration> enumeration) noexcept;

} // namespace khaoz::worlddata::map
