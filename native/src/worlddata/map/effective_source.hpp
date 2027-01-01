#pragma once

#include "effective_source_input.hpp"
#include "scoped_acquisition.hpp"

namespace khaoz::worlddata::map {

struct effective_source_data;
using effective_session_result = std::variant<std::unique_ptr<acquisition_source>, refusal, exact_status>;

struct effective_session_options {
    std::optional<std::span<const std::string_view>> discovery_surfaces{};
    std::shared_ptr<surface_page_budget> shared_budget{};
    scene_acquisition_admission* scene_admission = nullptr;
    surface_payload_observer payloads{};
};

class effective_source {
  public:
    [[nodiscard]] static lattice_result<effective_source>
    build(effective_source_input input, std::shared_ptr<const void> owner,
          std::span<const std::string_view> excluded = {}) noexcept;

    [[nodiscard]] effective_session_result open(const space_scope& scope,
                                                const effective_session_options& options = {}) const noexcept;
    [[nodiscard]] std::string_view snapshot_id() const noexcept;
    [[nodiscard]] std::string_view root_sha256() const noexcept;
    [[nodiscard]] bool has_surfaces() const noexcept;
    [[nodiscard]] bool owns_surface(std::string_view id) const noexcept;
    [[nodiscard]] std::span<const effective_record_pose> record_poses() const noexcept;
    [[nodiscard]] std::span<const space_storey> storeys() const noexcept;
    /// Every patch of the context in key order, also one whose surface this source does not own.
    [[nodiscard]] std::span<const effective_patch_input> patches() const noexcept;

  private:
    explicit effective_source(std::shared_ptr<const effective_source_data> data) noexcept : data_(std::move(data)) {}
    std::shared_ptr<const effective_source_data> data_;
};

} // namespace khaoz::worlddata::map
