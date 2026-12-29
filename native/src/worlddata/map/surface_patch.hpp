#pragma once

#include "../common/sha256.hpp"
#include "patch_findings.hpp"
#include "surface_records.hpp"

#include <memory>
#include <memory_resource>
#include <string>
#include <vector>

namespace khaoz::worlddata::map {

struct surface_cell {
    std::uint16_t underlay;
    std::uint16_t overlay;
    std::uint8_t cut;
    std::uint8_t rotation;
    std::uint8_t flags;
    std::uint8_t topology;
};

static_assert(sizeof(surface_cell) == 8);

struct corner_dependency {
    std::int32_t x;
    std::int32_t z;
    patch_key_view owner;
    lattice_address address;
};

struct edge_subdivision {
    std::int32_t x;
    std::int32_t z;
    std::uint8_t edge;
    std::int32_t segments;
};

struct patch_rectangle {
    std::int32_t min_x;
    std::int32_t min_z;
    std::int32_t width;
    std::int32_t depth;
};

struct surface_patch_view {
    patch_key_view key;
    patch_rectangle rectangle;
    std::span<const std::int32_t> heights;
    std::span<const surface_cell> cells;
    std::span<const std::uint64_t> presence;
    std::span<const corner_dependency> corner_dependencies;
    std::span<const edge_subdivision> edge_subdivisions;
    std::span<const topology_record> records;
};

class patch_storage;

class surface_patch {
  public:
    ~surface_patch();
    surface_patch(surface_patch&&) noexcept;
    surface_patch& operator=(surface_patch&&) noexcept;
    [[nodiscard]] const surface_patch_view& data() const noexcept;

  private:
    friend class patch_storage;
    explicit surface_patch(std::unique_ptr<patch_storage>) noexcept;
    std::unique_ptr<patch_storage> storage_;
};

struct patch_error {
    refusal first;
    patch_findings findings;
};

using patch_result = std::variant<surface_patch, patch_error>;
using patch_bytes_result = std::variant<std::string, refusal>;
using patch_digest_result = std::variant<digest256, refusal>;

/// The optional storage resource must outlive the returned patch.
[[nodiscard]] patch_result
decode_surface_patch(std::string_view bytes, patch_key_view expected_key,
                     std::pmr::memory_resource& storage = *std::pmr::get_default_resource()) noexcept;
[[nodiscard]] patch_bytes_result encode_surface_patch(const surface_patch& patch) noexcept;
[[nodiscard]] patch_digest_result surface_patch_digest(const surface_patch& patch) noexcept;
[[nodiscard]] patch_digest_result surface_record_digest(patch_key_view anchor, const topology_record& record) noexcept;

} // namespace khaoz::worlddata::map
