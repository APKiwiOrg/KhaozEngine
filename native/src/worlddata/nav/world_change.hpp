#pragma once

#include "old_block_tally.hpp"

namespace khaoz::worlddata::nav {

/// One change of a world. It counts beside the server's lock, and publishes under it only what fits together with every
/// hold that came since the count.
class world_change {
  public:
    world_change(path_world_store& stream, std::span<const std::shared_ptr<const block>> put,
                 std::span<const block_place> remove);

    /// Counts what the holds would keep and asks the oldest to let go. False when that is still too much, or when new
    /// holds overtook too many counts.
    [[nodiscard]] bool fits();
    /// False when a hold that came since is too much, and the change has to count again.
    [[nodiscard]] bool publish();

  private:
    path_world_store& stream_;
    world_budget& budget_;
    const block_retirement_scope defer_;
    std::shared_ptr<const path_world> list_;
    std::vector<block_lifetime> removed_, history_;
    const std::unique_lock<std::mutex> counting_;
    std::optional<old_block_tally> tally_;
    int counts_{};
};

} // namespace khaoz::worlddata::nav
