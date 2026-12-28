#pragma once

#include <bit>
#include <cstdint>

namespace khaoz::worlddata {

struct siphash_key {
    std::uint64_t low;
    std::uint64_t high;
};

[[nodiscard]] const siphash_key& process_text_key();

// SipHash-1-3 for table keys, following https://github.com/veorq/SipHash.
class siphash13 {
  public:
    explicit constexpr siphash13(siphash_key key) noexcept
        : v0_(0x736f6d6570736575ULL ^ key.low), v1_(0x646f72616e646f6dULL ^ key.high),
          v2_(0x6c7967656e657261ULL ^ key.low), v3_(0x7465646279746573ULL ^ key.high) {}

    constexpr void append_byte(std::uint8_t byte) noexcept {
        tail_ |= std::uint64_t{byte} << (8U * (length_ & 7U));
        if ((++length_ & 7U) == 0) {
            compress(tail_);
            tail_ = 0;
        }
    }

    constexpr void append_unit(char16_t unit) noexcept {
        append_byte(static_cast<std::uint8_t>(unit));
        append_byte(static_cast<std::uint8_t>(unit >> 8U));
    }

    [[nodiscard]] constexpr std::uint64_t finish() const noexcept {
        auto final = *this;
        final.compress(tail_ | ((length_ & 0xffU) << 56U));
        final.v2_ ^= 0xffU;
        final.round();
        final.round();
        final.round();
        return final.v0_ ^ final.v1_ ^ final.v2_ ^ final.v3_;
    }

  private:
    constexpr void compress(std::uint64_t word) noexcept {
        v3_ ^= word;
        round();
        v0_ ^= word;
    }

    constexpr void round() noexcept {
        v0_ += v1_;
        v1_ = std::rotl(v1_, 13) ^ v0_;
        v0_ = std::rotl(v0_, 32);
        v2_ += v3_;
        v3_ = std::rotl(v3_, 16) ^ v2_;
        v0_ += v3_;
        v3_ = std::rotl(v3_, 21) ^ v0_;
        v2_ += v1_;
        v1_ = std::rotl(v1_, 17) ^ v2_;
        v2_ = std::rotl(v2_, 32);
    }

    std::uint64_t v0_, v1_, v2_, v3_;
    std::uint64_t tail_ = 0;
    std::uint64_t length_ = 0;
};

} // namespace khaoz::worlddata
