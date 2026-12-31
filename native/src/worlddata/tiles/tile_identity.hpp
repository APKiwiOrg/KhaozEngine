#pragma once

#include "admission.hpp"
#include "byte_codec.hpp"

namespace khaoz::worlddata::tiles {

using hash_cases = std::map<std::pair<int32_t, int32_t>, std::u16string>;

struct tile_geometry;

[[nodiscard]] digest256 world_identity(const fp::FpScope&, const version&, const hash_cases&);
[[nodiscard]] digest256 catalog_identity(const fp::FpScope&, const version&);
[[nodiscard]] digest256 combined_identity(const fp::FpScope&, const version&, const hash_cases&);
[[nodiscard]] digest256 manifest_identity(const fp::FpScope&, const version*, tile_geometry, const hash_cases&);
[[nodiscard]] khaoz_status manifest_hash_inputs(std::span<const khaoz_tiles_hash_case>, hash_cases&, refusal_detail&);

[[nodiscard]] khaoz_status identity_inputs(const version&, const khaoz_tiles_read_context&, uint32_t kind,
                                           std::span<const khaoz_tiles_hash_case>, hash_cases&, refusal_detail&);
} // namespace khaoz::worlddata::tiles
