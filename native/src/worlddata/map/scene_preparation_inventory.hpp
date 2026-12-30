#pragma once

#include "space_effective_view.hpp"

#include <cstdint>

namespace khaoz::worlddata::map {

class effective_product;
class scoped_scene;
class sealed_effective_context;
struct effective_enumeration;
struct effective_source_input;
struct scene_witness;

[[nodiscard]] std::uint64_t scene_context_workspace(const effective_enumeration& enumeration) noexcept;
[[nodiscard]] std::uint64_t scene_product_workspace(const effective_source_input& source) noexcept;
/// What a product keeps of placed buildings: names, lists and patches with their records.
[[nodiscard]] std::uint64_t scene_kept_geometry(const sealed_effective_context& context) noexcept;
[[nodiscard]] std::uint64_t scene_product_inventory(const effective_product& product) noexcept;
[[nodiscard]] std::uint64_t scene_publication_index(const effective_source_input& source,
                                                    const map_effective_view& view) noexcept;
[[nodiscard]] std::uint64_t scene_publication_inventory(const scoped_scene& scene,
                                                        const scene_witness& witness) noexcept;
[[nodiscard]] std::uint64_t scene_publication_excluded_bytes(const scoped_scene& scene) noexcept;

} // namespace khaoz::worlddata::map
