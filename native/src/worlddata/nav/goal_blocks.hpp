#pragma once

#include "path_world.hpp"

namespace khaoz::worlddata::nav {

/// The versions of the loaded blocks under a goal whose cells the caller chose. The search reads them later than the
/// caller did, and a rank means another place once they are replaced.
class goal_blocks {
  public:
    void clear() noexcept { rows_.clear(); }
    /// Notes the loaded blocks under a box of columns.
    void note(const path_world& world, const goal_box& columns);
    [[nodiscard]] bool same_in(const path_world& next) const noexcept;
    [[nodiscard]] std::size_t storage_bytes() const noexcept { return rows_.capacity() * sizeof(entry); }

  private:
    struct entry {
        block_place place;
        digest256 hash;
    };

    std::vector<entry> rows_;
};

} // namespace khaoz::worlddata::nav
