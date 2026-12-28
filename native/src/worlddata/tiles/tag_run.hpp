#pragma once

#include <cstddef>
#include <cstdint>
#include <iterator>
#include <optional>
#include <string_view>

namespace khaoz::worlddata::tiles {

/// The tags of one row, read one after the other out of their run. It borrows the block.
class tag_run {
  public:
    class iterator {
      public:
        using value_type = std::optional<std::u16string_view>;
        using difference_type = std::ptrdiff_t;
        iterator() = default;
        [[nodiscard]] value_type operator*() const noexcept;
        iterator& operator++() noexcept;
        void operator++(int) noexcept { ++*this; }
        [[nodiscard]] bool operator==(const iterator&) const = default;

      private:
        friend class tag_run;
        iterator(const char16_t* at, std::uint32_t left) noexcept : at_(at), left_(left) {}
        const char16_t* at_ = nullptr;
        std::uint32_t left_ = 0;
    };

    tag_run() = default;
    explicit tag_run(std::u16string_view units) noexcept : units_(units) {}
    [[nodiscard]] std::uint32_t size() const noexcept;
    [[nodiscard]] iterator begin() const noexcept;
    [[nodiscard]] iterator end() const noexcept;

  private:
    std::u16string_view units_;
};
static_assert(std::input_iterator<tag_run::iterator>);

} // namespace khaoz::worlddata::tiles
