#pragma once

#include "piece_refusal.hpp"

#include <bit>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <span>
#include <type_traits>
#include <vector>

namespace khaoz::worlddata::nav {

static_assert(std::endian::native == std::endian::little, "Files hold little endian numbers.");

/// Collects the numbers of one section.
class byte_sink {
  public:
    template <class T> void value(T value) {
        static_assert(std::is_trivially_copyable_v<T>);
        append(std::as_bytes(std::span(&value, 1)));
    }
    void append(std::span<const std::byte> bytes) { bytes_.insert(bytes_.end(), bytes.begin(), bytes.end()); }
    void bytes(std::span<const uint8_t> values) { append(std::as_bytes(values)); }
    /// All first bytes, then all second ones and so on, so that a packer finds what repeats.
    template <class T> void planes(const std::vector<T>& values) {
        for (std::size_t byte = 0; byte < sizeof(T); ++byte)
            for (const auto value : values)
                bytes_.push_back(static_cast<std::byte>(static_cast<std::make_unsigned_t<T>>(value) >> (8 * byte)));
    }
    void bits(const std::vector<uint8_t>& flags) {
        const auto first = bytes_.size();
        bytes_.resize(first + (flags.size() + 7) / 8);
        for (std::size_t i = 0; i < flags.size(); ++i)
            bytes_[first + i / 8] |= static_cast<std::byte>(flags[i] << (i % 8));
    }
    [[nodiscard]] const std::vector<std::byte>& data() const noexcept { return bytes_; }

  private:
    std::vector<std::byte> bytes_;
};

/// Reads one section and never past its end. What a count needs is there before any memory is taken for it.
class byte_source {
  public:
    byte_source(std::span<const std::byte> bytes, piece_position at) noexcept : bytes_(bytes), at_(at) {}

    [[nodiscard]] std::span<const std::byte> take(std::size_t size) {
        if (size > bytes_.size())
            refuse(KHAOZ_NAV_PIECE_REASON_LENGTH);
        const auto taken = bytes_.first(size);
        bytes_ = bytes_.subspan(size);
        return taken;
    }
    template <class T> [[nodiscard]] T value() {
        T result;
        std::memcpy(&result, take(sizeof(T)).data(), sizeof(T));
        return result;
    }
    template <class T> [[nodiscard]] std::vector<T> rows(std::size_t count) {
        if (count > bytes_.size() / sizeof(T))
            refuse(KHAOZ_NAV_PIECE_REASON_LENGTH);
        const auto from = take(count * sizeof(T));
        std::vector<T> result(count);
        if (count != 0)
            std::memcpy(result.data(), from.data(), from.size());
        return result;
    }
    [[nodiscard]] std::vector<uint8_t> bytes(std::size_t count) { return rows<uint8_t>(count); }
    template <class T> [[nodiscard]] std::vector<T> planes(std::size_t count) {
        if (count > bytes_.size() / sizeof(T))
            refuse(KHAOZ_NAV_PIECE_REASON_LENGTH);
        const auto from = take(count * sizeof(T));
        std::vector<T> result(count);
        for (std::size_t i = 0; i < count; ++i) {
            uint64_t bits = 0;
            for (std::size_t byte = 0; byte < sizeof(T); ++byte)
                bits |= std::to_integer<uint64_t>(from[byte * count + i]) << (8 * byte);
            result[i] = static_cast<T>(bits);
        }
        return result;
    }
    [[nodiscard]] std::vector<uint8_t> bits(std::size_t count) {
        const auto from = take((count + 7) / 8);
        std::vector<uint8_t> result(count);
        for (std::size_t i = 0; i < count; ++i)
            result[i] = std::to_integer<uint8_t>(from[i / 8] >> (i % 8) & std::byte{1});
        if (count % 8 != 0 && std::to_integer<unsigned>(from.back()) >> (count % 8) != 0)
            refuse(KHAOZ_NAV_PIECE_REASON_ORDER);
        return result;
    }
    [[nodiscard]] bool done() const noexcept { return bytes_.empty(); }
    void end() const {
        if (!done())
            refuse(KHAOZ_NAV_PIECE_REASON_LENGTH);
    }
    [[noreturn]] void refuse(uint32_t reason) const { refuse_piece(reason, at_); }

  private:
    std::span<const std::byte> bytes_;
    piece_position at_;
};

} // namespace khaoz::worlddata::nav
