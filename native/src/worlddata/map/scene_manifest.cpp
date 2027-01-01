#include "scene_manifest.hpp"

#include "scene_source.hpp"

namespace khaoz::worlddata::map {

void window_manifest::before_first_read(const scene_source& source) {
    if (compared_)
        return;
    source.compare_manifest(map_);
    compared_ = true;
}

void window_manifest::after_last_read(const scene_source& source) const { source.compare_manifest(map_); }

void scene_manifest::before_reads(const scene_source& source) const {
    if (window_ != nullptr)
        window_->before_first_read(source);
    else
        source.compare_manifest(*map_);
}

void scene_manifest::after_reads(const scene_source& source) const {
    if (window_ == nullptr)
        source.compare_manifest(*map_);
}

} // namespace khaoz::worlddata::map
