#pragma once

#include "foliage_anchor.hpp"
#include "recording_pass.hpp"

#include <vector>

namespace khaoz::render {

// Writes where the anchored batches of a record stand, once for their draws and shadows together.
class foliage_anchors {
  public:
    // Nothing for a batch that stands in the world, or whose block this record already wrote.
    void write(pass_context& context, foliage_anchor* anchor);
    void keep(pass_context& context) const;
    // Published or refused, the next record writes them again.
    void finish() noexcept;

  private:
    std::vector<foliage_anchor*> written_;
    std::vector<foliage_anchor_block> blocks_;
};

} // namespace khaoz::render
