#pragma once

#include <cstdint>

namespace khaoz::worlddata::tiles {

struct file_limits {
    static constexpr std::uint64_t mib = 1024ULL * 1024ULL;
    static constexpr std::uint64_t manifest_bytes = 128 * mib;
    static constexpr std::uint64_t region_bytes = 64 * mib;
    static constexpr std::uint64_t prefab_bytes = 128 * mib;
    static constexpr std::uint64_t catalog_bytes = 64 * mib;
    static constexpr std::uint64_t json_tokens = 2'097'152;
    static constexpr std::uint32_t planes = 256;
    static constexpr std::uint32_t resolved_catalogs = 4'096;
    static constexpr std::uint64_t foliage_samples = 16'777'216;
    static constexpr std::uint64_t prefab_samples = 16'777'216;
};

} // namespace khaoz::worlddata::tiles
