#pragma once

#include "lattice_answer.hpp"
#include "refusal_error.hpp"
#include "resource_pose.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <map>
#include <span>

namespace khaoz::worlddata::map {

class effective_annotation_frames {
  public:
    explicit effective_annotation_frames(std::span<const standalone_transform> frames) {
        for (const auto& row : frames)
            poses_.emplace(std::pair{row.kind, row.owner_id}, &row);
    }

    [[nodiscard]] const effective_transform* find(std::string_view kind, std::string_view id) const {
        const auto* row = find_row(kind, id);
        return row == nullptr ? nullptr : &row->pose;
    }

    [[nodiscard]] const standalone_transform* find_row(std::string_view kind, std::string_view id) const {
        const auto at = poses_.find({kind, id});
        return at == poses_.end() ? nullptr : at->second;
    }

  private:
    std::map<std::pair<std::string_view, std::string_view>, const standalone_transform*> poses_;
};

inline void require_annotation_exact(exact_status status) {
    if (status != exact_status::ok)
        reject(refusal(refusal_reason::geometry_not_representable));
}

inline std::int16_t annotation_frame_index(exact_value value) noexcept {
    const auto index = std::nearbyint(value.to_single() / 128.F);
    return static_cast<std::int16_t>(std::clamp(index, static_cast<float>(std::numeric_limits<std::int16_t>::min()),
                                                static_cast<float>(std::numeric_limits<std::int16_t>::max())));
}

inline exact_value exact_annotation_value(float local) {
    exact_value value;
    require_annotation_exact(exact_value::from_single(local, value));
    return value;
}

template <typename T> T annotation_geometry(lattice_result<T> result) {
    return lattice_value(std::move(result),
                         [](exact_status) { reject(refusal(refusal_reason::geometry_not_representable)); });
}

} // namespace khaoz::worlddata::map
