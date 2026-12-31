#pragma once

#include "collider_rows.hpp"

#include <array>
#include <bit>
#include <cstdint>
#include <span>
#include <type_traits>

namespace khaoz::worlddata::tiles {

class collider_hash {
  public:
    void add(const static_collider& collider, const ground_mesh* mesh) {
        static_assert(std::endian::native == std::endian::little);
        constexpr auto magic = std::bit_cast<std::array<std::uint8_t, 4>>(std::uint32_t{0x4b45434c});
        const std::array header{
            static_cast<std::uint8_t>(collider.kind), magic[0], magic[1], magic[2], magic[3], std::uint8_t{1},
            static_cast<std::uint8_t>(mesh ? 2U : 4U)};
        hash_.append(std::as_bytes(std::span(header)));
        if (mesh) {
            append(static_cast<std::int32_t>(mesh->positions.size()));
            static_assert(sizeof(vec3) == 3 * sizeof(float));
            hash_.append(std::as_bytes(std::span(mesh->positions)));
            append(static_cast<std::int32_t>(mesh->indices.size()));
            hash_.append(std::as_bytes(std::span(mesh->indices)));
        } else {
            append(std::array{collider.half_extents.x, collider.half_extents.y, collider.half_extents.z});
        }
        const auto& turn = collider.orientation;
        append(std::array{collider.centre.x, collider.centre.y, collider.centre.z, turn.x, turn.y, turn.z, turn.w});
    }

    [[nodiscard]] digest256 finish() const { return hash_.digest(); }

  private:
    template <class T> void append(const T& value) {
        static_assert(std::is_trivially_copyable_v<T>);
        hash_.append(std::as_bytes(std::span(&value, 1)));
    }
    sha256_stream hash_;
};

} // namespace khaoz::worlddata::tiles
