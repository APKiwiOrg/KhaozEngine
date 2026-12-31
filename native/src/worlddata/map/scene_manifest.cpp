#include "scene_manifest.hpp"

#include "scene_capture_checks.hpp"

#include <limits>

namespace khaoz::worlddata::map {
namespace {

void compare(const open_map& map, const map_lease& lease) {
    scene_scan unlimited({.scanned_bytes = std::numeric_limits<std::int64_t>::max()});
    attest_scene_manifest(map, lease, unlimited);
}

} // namespace

void window_manifest::before_first_read(const map_lease& lease) {
    if (compared_)
        return;
    compare(map_, lease);
    compared_ = true;
}

void window_manifest::after_last_read(const map_lease& lease) const { compare(map_, lease); }

void scene_manifest::before_reads(const map_lease& lease) const {
    if (window_ != nullptr)
        window_->before_first_read(lease);
    else
        compare(*map_, lease);
}

void scene_manifest::after_reads(const map_lease& lease) const {
    if (window_ == nullptr)
        compare(*map_, lease);
}

} // namespace khaoz::worlddata::map
