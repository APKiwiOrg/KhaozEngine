#pragma once

#include "scene_acquisition_admission.hpp"
#include "scene_native.hpp"
#include "scoped_acquisition.hpp"

#include <cstddef>
#include <functional>
#include <optional>
#include <vector>

namespace khaoz::worlddata::map {

/// The records that lie over the windows of a scene and that no patch there has brought, because no ground lies under
/// them or only ground that they do not touch. Each is read with what it names and for its own sake: its patch is no
/// ground of the scene and brings nothing else.
class scene_lone_records {
  public:
    /// Whether the scene holds a record already.
    using holds = std::function<bool(const record_ref&)>;

    scene_lone_records(const scene_native_ground& scene, std::shared_ptr<const stored_ground> ground,
                       const space_query_limits& limits)
        : scene_(&scene), ground_(std::move(ground)), limits_(limits),
          next_window_(scene.searched ? 0 : scene.windows.size()) {}

    /// Reads the records of the next window that lacks one. Nothing when no window does any more.
    [[nodiscard]] std::optional<scoped_acquisition_result> next(const holds& held, scene_acquisition_admission* shared,
                                                                scene_acquisition_admission::workspace* workspace);
    /// The records that the last answer has read for a window.
    [[nodiscard]] std::span<const record_ref> read() const noexcept { return read_; }

  private:
    const scene_native_ground* scene_;
    std::shared_ptr<const stored_ground> ground_;
    space_query_limits limits_;
    std::vector<record_ref> read_;
    std::size_t next_window_;
};

/// The smallest window in which a rectangle of the world lies.
[[nodiscard]] space_scope scope_around(const membership_rect& rect, const space_query_limits& limits);

} // namespace khaoz::worlddata::map
