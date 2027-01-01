#pragma once

namespace khaoz::worlddata::map {

class open_map;
class scene_source;

/// The two comparisons of map.json that cover every read of one window.
class window_manifest {
  public:
    explicit window_manifest(const open_map& map) noexcept : map_(map) {}
    window_manifest(const window_manifest&) = delete;
    window_manifest& operator=(const window_manifest&) = delete;

    /// Compares at the first call only.
    void before_first_read(const scene_source& source);
    void after_last_read(const scene_source& source) const;

  private:
    const open_map& map_;
    bool compared_ = false;
};

/// Who compares map.json with the pinned generation: the acquisition itself, or the window that it belongs to.
class scene_manifest {
  public:
    // Implicit, so that an acquisition takes either.
    scene_manifest(const open_map& map) noexcept : map_(&map) {}
    scene_manifest(window_manifest& window) noexcept : window_(&window) {}
    /// For a source that compares itself.
    scene_manifest() noexcept = default;

    void before_reads(const scene_source& source) const;
    /// Leaves the comparison to the window, which may read on.
    void after_reads(const scene_source& source) const;

  private:
    const open_map* map_ = nullptr;
    window_manifest* window_ = nullptr;
};

} // namespace khaoz::worlddata::map
