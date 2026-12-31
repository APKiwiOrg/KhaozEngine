#pragma once

#include "map_root.hpp"
#include "map_tile_findings.hpp"
#include "map_tile_hash.hpp"

#include <cstdint>
#include <optional>
#include <span>
#include <string_view>
#include <variant>

namespace khaoz::worlddata::map {

struct authored_options {
    std::optional<std::string_view> builder_id;
    std::int32_t builder_version = 0;
    std::optional<std::string_view> options_hash;
    std::int32_t resolver_version = 1;
};

struct authored_patch_fact {
    patch_key_view key;
    std::string_view digest;
};

using authored_identity_result = std::variant<std::string, no_digest, refusal>;
using pinned_authored_identity_result = std::variant<std::string, no_digest, map_tile_failure>;

[[nodiscard]] map_hash_result project_authored_identity(std::string_view root_digest, std::string_view content_digest,
                                                        std::span<const authored_patch_fact> patches,
                                                        std::string_view closure,
                                                        const authored_options& options) noexcept;
/// The identity of a map in format 10, whose world digest covers its settings and everything in its squares.
[[nodiscard]] map_hash_result project_world_identity(std::string_view world_digest, std::string_view closure,
                                                     const authored_options& options) noexcept;
[[nodiscard]] std::optional<refusal> validate_authored_identity(const map_root& root,
                                                                const authored_options& options) noexcept;
[[nodiscard]] authored_identity_result hash_map_document_identity(const map_root& root, std::string_view closure,
                                                                  const authored_options& options) noexcept;
[[nodiscard]] pinned_authored_identity_result hash_pinned_map_identity(const map_root& root, std::string_view directory,
                                                                       std::span<const authored_patch_fact> patches,
                                                                       std::string_view closure,
                                                                       const authored_options& options) noexcept;

} // namespace khaoz::worlddata::map
