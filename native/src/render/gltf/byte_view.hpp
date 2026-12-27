#pragma once

#include "refusal.hpp"

#include <bit>
#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::render::gltf {

// Bytes of the file with a range check on every access and unaligned little endian loads.
class byte_view {
  public:
    byte_view() = default;
    byte_view(std::span<const std::byte> bytes, subject at) noexcept : bytes_(bytes), at_(at) {}

    [[nodiscard]] std::uint64_t size() const noexcept { return bytes_.size(); }
    [[nodiscard]] std::span<const std::byte> bytes() const noexcept { return bytes_; }
    [[nodiscard]] byte_view about(subject at) const noexcept { return {bytes_, at}; }

    [[nodiscard]] byte_view slice(std::uint64_t offset, std::uint64_t length) const {
        require(offset, length);
        return {bytes_.subspan(static_cast<std::size_t>(offset), static_cast<std::size_t>(length)), at_};
    }

    [[nodiscard]] std::uint8_t u8(std::uint64_t offset) const {
        require(offset, 1);
        return static_cast<std::uint8_t>(load<1>(offset));
    }

    [[nodiscard]] std::uint16_t u16(std::uint64_t offset) const {
        require(offset, 2);
        return static_cast<std::uint16_t>(load<2>(offset));
    }

    [[nodiscard]] std::uint32_t u32(std::uint64_t offset) const {
        require(offset, 4);
        return load<4>(offset);
    }

    [[nodiscard]] float f32(std::uint64_t offset) const { return std::bit_cast<float>(u32(offset)); }

  private:
    void require(std::uint64_t offset, std::uint64_t length) const {
        if (offset > size() || length > size() - offset)
            refuse(refusal_reason::range_outside_bytes, at_, offset, size());
    }

    template <unsigned Count> [[nodiscard]] std::uint32_t load(std::uint64_t offset) const noexcept {
        const std::byte* from = bytes_.data() + static_cast<std::size_t>(offset);
        std::uint32_t value = 0;
        for (unsigned index = 0; index < Count; ++index)
            value |= std::to_integer<std::uint32_t>(from[index]) << (8U * index);
        return value;
    }

    std::span<const std::byte> bytes_;
    subject at_;
};

} // namespace khaoz::render::gltf
