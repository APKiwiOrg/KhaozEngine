#pragma once

#include "effective_children.hpp"
#include "effective_source_input.hpp"

#include <string>
#include <vector>

namespace khaoz::worlddata::map {

struct water_body;
class effective_context;
using effective_context_result = std::variant<std::shared_ptr<const effective_context>, refusal>;

class sealed_effective_context {
  public:
    [[nodiscard]] effective_source_input source() const noexcept;
    [[nodiscard]] std::span<const water_body* const> water_sources() const noexcept;
    [[nodiscard]] std::span<const effective_authored_patch> authored_patches() const noexcept;
    /// What the rows, names and lists of placed buildings take. The inventory charges the patches themselves.
    [[nodiscard]] std::uint64_t geometry_bytes() const noexcept;

  private:
    friend effective_context_result build_effective_context(std::shared_ptr<const effective_enumeration>) noexcept;
    friend effective_context_result rebuild_effective_context(const std::shared_ptr<const effective_context>&,
                                                              std::span<const standalone_transform>) noexcept;
    friend struct effective_context_draft;
    struct backing;
    std::shared_ptr<const backing> geometry_;
    std::vector<effective_surface> surfaces_;
    std::vector<effective_record_pose> record_poses_;
    std::string digest_;
};

class effective_context {
  public:
    [[nodiscard]] effective_source_input source() const noexcept { return sealed_->source(); }
    [[nodiscard]] std::span<const water_body* const> water_sources() const noexcept { return sealed_->water_sources(); }
    [[nodiscard]] const effective_enumeration& enumeration() const noexcept { return *enumeration_; }
    [[nodiscard]] const std::shared_ptr<const sealed_effective_context>& sealed() const noexcept { return sealed_; }

  private:
    friend effective_context_result build_effective_context(std::shared_ptr<const effective_enumeration>) noexcept;
    friend effective_context_result rebuild_effective_context(const std::shared_ptr<const effective_context>&,
                                                              std::span<const standalone_transform>) noexcept;
    std::shared_ptr<const effective_enumeration> enumeration_;
    std::shared_ptr<const sealed_effective_context> sealed_;
};

/// Installs the full enumeration over its retained authored selection.
[[nodiscard]] effective_context_result
build_effective_context(std::shared_ptr<const effective_enumeration> enumeration) noexcept;

/// Replaces poses and the digest while retaining the initial context's geometry.
[[nodiscard]] effective_context_result
rebuild_effective_context(const std::shared_ptr<const effective_context>& initial,
                          std::span<const standalone_transform> transforms) noexcept;

} // namespace khaoz::worlddata::map
