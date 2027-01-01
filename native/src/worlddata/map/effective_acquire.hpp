#pragma once

#include "composed_source.hpp"

namespace khaoz::worlddata::map {

[[nodiscard]] scoped_acquisition_result acquire_effective(const effective_source& source,
                                                          const acquisition_request& request,
                                                          const effective_session_options& options = {}) noexcept;
[[nodiscard]] scoped_acquisition_result acquire_effective(const composed_source& source,
                                                          const acquisition_request& request,
                                                          const effective_session_options& options = {}) noexcept;

/// The session must attest the source identity before discovery.
[[nodiscard]] scoped_acquisition_result
acquire_effective(acquisition_source& session, const acquisition_request& request, acquisition_identity expected,
                  std::span<const effective_record_pose> poses, std::span<const space_storey> storeys = {},
                  std::span<const effective_patch_input> patches = {}) noexcept;

} // namespace khaoz::worlddata::map
