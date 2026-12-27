#pragma once

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::worlddata {

using digest256 = std::array<std::byte, 32>;

[[nodiscard]] digest256 sha256(std::span<const std::byte> input);

namespace detail {

enum class sha256_backend : std::uint8_t { portable, arm_sha2, x86_sha };

inline constexpr std::size_t sha256_block_bytes = 64;
using sha256_state = std::array<std::uint32_t, 8>;
using sha256_compress = void (*)(sha256_state&, std::span<const std::byte>) noexcept;

[[nodiscard]] sha256_backend selected_sha256_backend() noexcept;
void check_sha256_length(std::uint64_t length);

} // namespace detail

/// SHA-256 of input that arrives in pieces.
class sha256_stream {
  public:
    sha256_stream() noexcept : sha256_stream(detail::selected_sha256_backend()) {}
    /// For tests. Every processor runs the selected backend and the portable one, and no other.
    explicit sha256_stream(detail::sha256_backend backend) noexcept;

    void append(std::span<const std::byte> bytes);
    /// The digest of everything appended so far. More can follow.
    [[nodiscard]] digest256 digest() const;

  private:
    friend struct sha256_stream_test_access;

    detail::sha256_compress compress_;
    detail::sha256_state state_;
    std::array<std::byte, detail::sha256_block_bytes> pending_{};
    std::uint64_t length_ = 0;
};

} // namespace khaoz::worlddata
