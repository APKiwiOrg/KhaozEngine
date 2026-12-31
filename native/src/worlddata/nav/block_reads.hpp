#pragma once

#include "path_world.hpp"

namespace khaoz::worlddata::nav {

inline constexpr uint32_t default_block_limit = KHAOZ_NAV_DEFAULT_BLOCK_LIMIT;

/// The distinct blocks a question has needed, and the revisions of the ones it could read.
class block_reads {
  public:
    void begin(uint32_t limit, bool closed);
    [[nodiscard]] bool observe(block_place place, const block* facts) noexcept {
        return (facts && facts == last_) || record(place, facts);
    }
    [[nodiscard]] bool compatible(const path_world& next) const noexcept;
    void take_list(const path_world& next, bool closed) noexcept;
    void set_closed(bool close) noexcept { close_missing_ |= close; }
    [[nodiscard]] bool fits(std::size_t more) const noexcept { return more <= limit_ - used_; }
    [[nodiscard]] bool limited() const noexcept { return limited_; }
    [[nodiscard]] bool closes_missing() const noexcept { return close_missing_; }
    [[nodiscard]] bool used_closed() const noexcept { return used_closed_; }
    [[nodiscard]] std::size_t storage_bytes() const noexcept;

  private:
    struct entry {
        block_place place;
        const block* facts;
        std::size_t slot;
        bool closed;
    };

    [[nodiscard]] bool record(block_place place, const block* facts) noexcept;

    std::vector<entry> entries_;
    std::vector<std::size_t> table_;
    const block* last_{};
    uint32_t limit_{}, used_{};
    bool close_missing_{}, used_closed_{}, limited_{};
};

} // namespace khaoz::worlddata::nav
