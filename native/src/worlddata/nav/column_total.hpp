#pragma once

#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>

namespace khaoz::worlddata::nav {

class column_total {
  public:
    void add(std::size_t surfaces) noexcept { total_ += static_cast<decltype(total_)>(surfaces); }
    [[nodiscard]] std::optional<uint32_t> count() const noexcept {
        if (total_ > std::numeric_limits<uint32_t>::max())
            return std::nullopt;
        return static_cast<uint32_t>(total_);
    }

  private:
    uint64_t total_{};
};

} // namespace khaoz::worlddata::nav
