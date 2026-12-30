#pragma once

#include "refusal_error.hpp"
#include "scene_generation.hpp"

#include <exception>
#include <type_traits>
#include <utility>

namespace khaoz::worlddata::map {

struct scene_refused final : std::exception {
    scene_refused(scene_status state, std::optional<refusal> reason) noexcept
        : status(state), detail(std::move(reason)) {}

    scene_status status;
    std::optional<refusal> detail;
};

struct scene_capacity_demand {
    std::uint64_t requested;
    std::int64_t allowance;
};

void validate_scene_limits(const scene_scan_limits& limits);
[[nodiscard]] scene_box checked_scene_world(const map_root& root);
void attest_scene_manifest(const open_map& map, const map_lease& lease, scene_scan& scan);
void require_scene_roots(const map_root& root, const asset_graph& graph);
void admit_resident_scene_patches(const map_root& root, scene_scan& scan);
void require_prospective_scene_rows(const scene_scan& scan, std::uint64_t count);
[[nodiscard]] scene_refused scene_failure(scene_metadata_failure failure) noexcept;
[[nodiscard]] scene_status scene_classify(const refusal& detail) noexcept;

template <typename T, typename... Other> T scene_value(std::variant<T, refusal, Other...> value) {
    if (auto* error = std::get_if<refusal>(&value))
        reject(*error);
    if constexpr (sizeof...(Other) != 0) {
        if (auto* exact = std::get_if<exact_status>(&value))
            throw scene_refused{
                scene_status::not_representable,
                refusal(refusal_reason::value_outside_range).actual_integer(static_cast<std::uint8_t>(*exact))};
    }
    if (auto* selected = std::get_if<T>(&value)) {
        if constexpr (std::is_trivially_copyable_v<T>)
            return *selected;
        else
            return std::move(*selected);
    }
    reject(refusal(refusal_reason::prefab_state_unreadable));
}

} // namespace khaoz::worlddata::map
