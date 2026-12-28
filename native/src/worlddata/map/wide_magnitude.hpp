#pragma once

#include "int128.hpp"

#include <cstddef>
#include <span>

namespace khaoz::worlddata::map::wide_detail {

using word = std::uint64_t;
using words = std::span<const word>;
using mutable_words = std::span<word>;

inline constexpr word unit_word = 1;
inline constexpr words unit{&unit_word, 1};

class scratch {
  public:
    explicit scratch(mutable_words storage) noexcept : available_(storage) {}
    mutable_words take(std::size_t count) noexcept;
    bool exhausted() const noexcept { return exhausted_; }

  private:
    mutable_words available_;
    bool exhausted_{};
};

words trim(words value) noexcept;
int compare(words a, words b) noexcept;
words add(scratch& memory, words a, words b) noexcept;
struct difference_operands {
    words larger;
    words smaller;
};

words subtract(scratch& memory, difference_operands values) noexcept;
words multiply(scratch& memory, words a, words b) noexcept;
words gcd(scratch& memory, words a, words b) noexcept;
words divide_exact(scratch& memory, words numerator, words denominator) noexcept;

} // namespace khaoz::worlddata::map::wide_detail
