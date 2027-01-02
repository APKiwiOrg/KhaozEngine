#pragma once

#include "surface_pages.hpp"

#include <cstddef>
#include <cstdint>
#include <map>
#include <set>
#include <utility>

namespace khaoz::worlddata::map {

/// How many changes of patch lead to each patch of a window, which is what its limit counts. The names of the patches
/// belong to the caller.
class patch_ways {
  public:
    [[nodiscard]] std::int64_t at(patch_key_view key) const { return changes_.at(key); }
    void lead(patch_key_view from, patch_key_view to, std::int64_t changes);
    void reach(patch_key_view key, std::int64_t changes);
    /// Finds the shortest way to each patch, because one can come after a longer one, and tells how many ways it took
    /// for that.
    std::size_t shorten();

  private:
    using patch_changes = std::pair<std::int64_t, patch_key_view>;
    struct changes_order {
        bool operator()(const patch_changes& a, const patch_changes& b) const noexcept;
    };

    std::map<patch_key_view, std::int64_t, surface_detail::key_less> changes_;
    std::map<patch_key_view, std::set<patch_changes, changes_order>, surface_detail::key_less> ways_;
};

} // namespace khaoz::worlddata::map
