#pragma once

#include "khaoz/khaoz_render.h"

#include <cstddef>
#include <optional>
#include <span>

namespace khaoz::render {

// Resolves a packet key to its mesh's bone count, or to nothing when the key is stale.
struct skinned_mesh_lookup {
    const void* context{};
    std::optional<uint32_t> (*bones)(const void*, uint64_t key) noexcept {};

    [[nodiscard]] std::optional<uint32_t> operator()(uint64_t key) const noexcept {
        return bones == nullptr ? std::nullopt : bones(context, key);
    }
};

struct skinned_row_failure {
    khaoz_render_reason reason;
    uint32_t row;
    uint64_t expected;
    uint64_t actual;
};

[[nodiscard]] std::size_t skinned_row_count(std::span<const std::byte> rows) noexcept;
[[nodiscard]] khaoz_render_skinned_instance skinned_row(std::span<const std::byte> rows, std::size_t index) noexcept;
[[nodiscard]] std::optional<skinned_row_failure> check_skinned_rows(std::span<const std::byte> rows,
                                                                    std::span<const std::byte> bones,
                                                                    skinned_mesh_lookup meshes) noexcept;

} // namespace khaoz::render
