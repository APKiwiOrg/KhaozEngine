#pragma once

#include "refusal.hpp"

#include <cstdint>

// A model file is input from outside. Nothing is allocated, indexed or looped over with a number from a file before
// it has passed one of these limits or a range check. They are constants, with no option and no override.
namespace khaoz::render::gltf {

struct limit {
    refusal_reason reason;
    std::uint64_t most;
};

namespace limits {

inline constexpr std::uint64_t mebibyte = std::uint64_t{1024} * 1024;
// The largest model of the engine and its games has 4.8 MB.
inline constexpr limit file_bytes{refusal_reason::file_too_large, 256 * mebibyte};
// yyjson needs about 16 bytes for each value, so the document of this much text stays under 256 MiB.
inline constexpr limit json_bytes{refusal_reason::json_too_large, 16 * mebibyte};
// All buffers together, data URIs decoded, so that several external buffers cannot add up past it.
inline constexpr limit buffer_bytes{refusal_reason::buffers_too_large, 512 * mebibyte};
// Every external file of a model together, buffers and images, each distinct path once.
inline constexpr limit external_bytes{refusal_reason::external_files_too_large, 512 * mebibyte};
inline constexpr limit json_depth{refusal_reason::json_too_deep, 64};
// Entries of any one table. The largest table today has 81.
inline constexpr limit table_entries{refusal_reason::table_too_long, 65536};
inline constexpr limit primitives{refusal_reason::too_many_primitives, 65536};
inline constexpr limit attributes{refusal_reason::too_many_attributes, 64};
inline constexpr limit node_depth{refusal_reason::node_too_deep, 256};
// Also for an accessor without a view, where no byte stands behind the count.
inline constexpr limit accessor_elements{refusal_reason::accessor_too_long, 16'777'216};
// Counted as 32 bits for each component, and four bytes more for each element of a sparse accessor, because 67 million
// MAT4 would be 4.3 GB and many accessors may point at the same few bytes.
inline constexpr limit decoded_bytes{refusal_reason::decoded_bytes_over_budget, 1024 * mebibyte};
// Counted for each use, so that many users of one large accessor cannot multiply the work.
inline constexpr limit visited_elements{refusal_reason::visits_over_budget, 268'435'456};
inline constexpr limit skinned_vertices{refusal_reason::vertices_over_budget, 4'194'304};
inline constexpr limit animation_keys{refusal_reason::keys_over_budget, 8'388'608};
inline constexpr limit geometry_corners{refusal_reason::corners_over_budget, 8'388'608};
inline constexpr limit weld_probes{refusal_reason::weld_probes_over_budget, 256};
inline constexpr limit string_bytes{refusal_reason::string_too_long, 4096};

// A sparse part has at most as many entries as its accessor has elements.
[[nodiscard]] constexpr limit sparse_entries(std::uint64_t elements) noexcept {
    return {refusal_reason::sparse_over_accessor, elements};
}

} // namespace limits

inline void require_within(const limit& allowed, std::uint64_t value, subject at) {
    if (value > allowed.most)
        refuse(allowed.reason, at, value, allowed.most);
}

} // namespace khaoz::render::gltf
