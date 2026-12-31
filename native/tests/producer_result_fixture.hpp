#pragma once

#include "khaoz/khaoz_producers.h"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstring>
#include <span>
#include <vector>

namespace khaoz::test {

/// The result of a producer call. It starts full of a pattern that a refusal leaves alone, and ends its rows itself.
template <class Result> class producer_answer {
  public:
    producer_answer() noexcept { fill(); }
    ~producer_answer() { static_cast<void>(end()); }
    producer_answer(const producer_answer&) = delete;
    producer_answer& operator=(const producer_answer&) = delete;

    /// Where the next call writes. The rows of the last one end.
    [[nodiscard]] Result* out() noexcept {
        static_cast<void>(end());
        return &value_;
    }

    [[nodiscard]] const Result* operator->() const noexcept { return &value_; }

    [[nodiscard]] bool untouched() const noexcept {
        std::array<std::byte, sizeof(Result)> bytes{};
        std::memcpy(bytes.data(), &value_, sizeof(value_));
        return std::ranges::all_of(bytes, [](std::byte value) { return value == pattern; });
    }

    khaoz_status end() noexcept {
        const auto token = untouched() ? 0 : value_.token;
        fill();
        return khaoz_producers_release(token);
    }

  private:
    static constexpr std::byte pattern{0x5a};

    void fill() noexcept { std::memset(&value_, std::to_integer<int>(pattern), sizeof(value_)); }

    Result value_{};
};

/// A copy of rows, to compare them with later.
template <class Row> [[nodiscard]] std::vector<std::byte> bytes_of(const Row* rows, std::size_t count) {
    const auto bytes = std::as_bytes(std::span(rows, count));
    return {bytes.begin(), bytes.end()};
}

} // namespace khaoz::test
