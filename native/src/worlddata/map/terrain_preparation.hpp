#pragma once

#include "answer_errors.hpp"
#include "refusal_error.hpp"
#include "scene_acquisition_admission.hpp"
#include "scoped_scene.hpp"
#include "terrain_byte_sizes.hpp"

#include <memory>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map {

inline std::uint64_t terrain_bytes_remaining(const scene_acquisition_admission& scene) {
    const auto limit = static_cast<std::uint64_t>(scene.limits().demand.prepared_bytes);
    const auto counts = scene.counts();
    return limit - counts.transient_bytes - counts.retained_bytes;
}

inline std::uint64_t terrain_published_bytes(const scene_acquisition_admission::workspace& workspace) noexcept {
    return workspace.bytes() + terrain_byte_sizes::receipt;
}

inline std::shared_ptr<const scene_acquisition_admission::retention>
publish_terrain(scene_acquisition_admission::workspace& workspace) {
    static_assert(sizeof(scene_acquisition_admission::retention) <= membership_byte_sizes::shared_control);
    return workspace.publish(terrain_published_bytes(workspace));
}

template <typename T, typename... Extra>
T terrain_value(std::variant<T, refusal, Extra...> result, const refusal& geometry) {
    if (auto* value = std::get_if<T>(&result))
        return std::move(*value);
    if (const auto* failure = std::get_if<refusal>(&result))
        reject(*failure);
    reject(geometry);
}

template <typename T, typename... Extra, typename Diagnostic>
T terrain_value_or(std::variant<T, refusal, Extra...> result, Diagnostic&& diagnostic) {
    if (auto* value = std::get_if<T>(&result))
        return std::move(*value);
    if (const auto* failure = std::get_if<refusal>(&result))
        reject(*failure);
    reject(diagnostic());
}

} // namespace khaoz::worlddata::map
