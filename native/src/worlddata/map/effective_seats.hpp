#pragma once

#include "composed_source.hpp"
#include "effective_children.hpp"
#include "support_selection.hpp"

namespace khaoz::worlddata::map {

using effective_product_source = std::variant<effective_source, composed_source>;

class scene_surface_admission;
struct effective_support_storage;

struct effective_support {
    std::shared_ptr<const effective_support_storage> storage;
    support_result result;
};

struct effective_resolved_placement {
    std::string_view id;
    std::string_view kind;
    std::optional<std::string_view> asset;
    std::optional<std::int64_t> number;
    prefab_transform presentation;
    std::span<const std::string_view> tags;
    std::size_t transform_rank;
};

struct effective_placement_support {
    std::string_view id;
    effective_support answer;
};

struct effective_support_request_row {
    std::string_view id;
    prefab_placement_binding request;
};

struct effective_seats {
    std::vector<effective_resolved_placement> placements;
    std::vector<std::string_view> placement_tags;
    std::vector<effective_placement_support> supports;
    std::vector<effective_support_request_row> requests;
    std::vector<standalone_transform> seated_transforms;
};

using effective_seat_result = std::variant<effective_seats, refusal>;

/// Resolves all placements against one initial source and then applies every seat delta.
[[nodiscard]] effective_seat_result resolve_effective_seats(const effective_enumeration& enumeration,
                                                            const effective_product_source& source,
                                                            std::span<const std::string_view> asset_hashes,
                                                            const space_query_limits& limits,
                                                            scene_surface_admission* admission = nullptr) noexcept;

[[nodiscard]] prefab_placement_binding world_support_request(const fp::FpScope& scope, prefab_placement_binding binding,
                                                             const effective_transform& pose);

/// The window in which a seat looks for its ground.
[[nodiscard]] space_scope support_seat_scope(exact_point point, const space_query_limits& limits);

struct effective_support_query {
    const effective_product_source& source;
    std::span<const std::string_view> asset_hashes;
    const space_query_limits& limits;
    std::string_view id;
    bool marker;
    scene_surface_admission* admission = nullptr;
};

/// Samples the exact point in a bounded window and retains only the selected support and its witness.
[[nodiscard]] effective_support sample_effective_support(const fp::FpScope& scope, exact_point point,
                                                         const prefab_placement_binding& binding,
                                                         const effective_support_query& input);

} // namespace khaoz::worlddata::map
