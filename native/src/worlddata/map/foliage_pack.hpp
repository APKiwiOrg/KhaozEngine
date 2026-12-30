#pragma once

#include "foliage.hpp"

#include <memory>
#include <span>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map::foliage {

inline constexpr std::size_t pack_header_bytes = 12;
inline constexpr std::size_t pack_row_bytes = 1064;
inline constexpr std::size_t pack_max_bytes = pack_header_bytes + max_chunks * pack_row_bytes;

[[nodiscard]] constexpr std::size_t pack_data_offset(std::size_t row) noexcept {
    return pack_header_bytes + row * pack_row_bytes + 40;
}

[[nodiscard]] std::variant<std::size_t, refusal> pack_byte_length(std::int32_t count) noexcept;

struct density_pack_row {
    coord key;
    digest256 sha256;
    std::span<const std::byte, density_bytes> values;
};

class density_pack;
using density_pack_result = std::variant<std::shared_ptr<const density_pack>, refusal>;

/// Verified KEFOLPK1 density rows borrow the one immutable wire buffer.
class density_pack {
  public:
    [[nodiscard]] static density_pack_result decode(std::vector<std::byte> bytes) noexcept;
    [[nodiscard]] std::size_t size() const noexcept { return (bytes_.size() - pack_header_bytes) / pack_row_bytes; }
    [[nodiscard]] std::optional<density_pack_row> at(std::size_t row) const noexcept;
    [[nodiscard]] std::optional<density_pack_row> find(coord key) const noexcept;

  private:
    explicit density_pack(std::vector<std::byte> bytes) noexcept : bytes_(std::move(bytes)) {}

    std::vector<std::byte> bytes_;
};

} // namespace khaoz::worlddata::map::foliage
