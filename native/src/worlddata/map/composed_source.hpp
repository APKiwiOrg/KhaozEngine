#pragma once

#include "effective_source.hpp"
#include "stored_ground.hpp"

namespace khaoz::worlddata::map {

struct composed_source_data;

[[nodiscard]] lattice_result<space_scope> composed_local_scope(const space_scope& scope, space_pose transform) noexcept;

class composed_source {
  public:
    [[nodiscard]] static lattice_result<composed_source> build(native_ground native, effective_source_input input,
                                                               std::shared_ptr<const void> owner) noexcept;

    [[nodiscard]] effective_session_result open(const space_scope& scope,
                                                const effective_session_options& options = {}) const noexcept;
    [[nodiscard]] std::string_view snapshot_id() const noexcept;
    [[nodiscard]] std::string_view root_sha256() const noexcept;
    [[nodiscard]] std::span<const effective_record_pose> record_poses() const noexcept;
    [[nodiscard]] std::span<const space_storey> storeys() const noexcept;
    [[nodiscard]] std::span<const effective_patch_input> patches() const noexcept;

  private:
    explicit composed_source(std::shared_ptr<const composed_source_data> data) noexcept : data_(std::move(data)) {}
    std::shared_ptr<const composed_source_data> data_;
};

} // namespace khaoz::worlddata::map
