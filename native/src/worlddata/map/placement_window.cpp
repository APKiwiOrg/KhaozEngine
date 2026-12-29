#include "placement_window.hpp"
#include "prism_peer_work.hpp"

#include "filled.hpp"
#include "membership_byte_sizes.hpp"
#include "refusal_error.hpp"
#include "root_surfaces.hpp"
#include "scene_generation.hpp"

#include <algorithm>
#include <exception>
#include <iterator>
#include <limits>
#include <map>
#include <new>
#include <set>
#include <stdexcept>
#include <tuple>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using status = scoped_scene_status;
using reason = refusal_reason;

struct window_failure {
    status state;
    std::optional<refusal> detail = std::nullopt;
    std::optional<refusal> capacity = std::nullopt;
};

struct window_refused final : std::exception {
    explicit window_refused(window_failure value) noexcept : failure(std::move(value)) {}
    window_failure failure;
};

std::int64_t count_value(std::uint64_t value) noexcept {
    return static_cast<std::int64_t>(
        std::min(value, static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max())));
}

using workspace = scene_acquisition_admission::workspace;

template <typename Value> Value demand(std::variant<Value, refusal> value) {
    if (auto* fail = std::get_if<refusal>(&value)) {
        const auto projected = fail->reason == reason::out_of_memory                ? status::out_of_memory
                               : fail->reason == reason::geometry_not_representable ? status::not_representable
                                                                                    : status::invalid;
        throw window_refused({projected, std::move(*fail)});
    }
    return std::move(*std::get_if<Value>(&value));
}

struct selected_cell {
    placement_cell_key key;
    std::size_t ordinal;
};

auto cell_order(const placement_cell_key& key) noexcept { return std::tuple{key.x, key.z, key.plane, key.cohort}; }

struct cell_less {
    bool operator()(const placement_cell_key& first, const placement_cell_key& second) const noexcept {
        const auto layer = ordinal_compare(first.layer, second.layer);
        return layer == 0 ? cell_order(first) < cell_order(second) : layer < 0;
    }
};

placement_cell_key member_key(std::span<const standalone_transform> poses, const routed_placement& row, float tile) {
    const auto pose = placement_pose(poses, *row.placement);
    return demand(placement_cell_for(row.layer->id, {pose.x, pose.z}, tile, row.roof));
}

std::vector<selected_cell> select_cells(float tile, std::span<const standalone_transform> poses,
                                        std::span<const routed_placement> routes, workspace& memory,
                                        std::size_t cluster_count) {
    auto index = memory.subscope();
    const auto node_bytes = sizeof(selected_cell) + membership_byte_sizes::tree_links;
    index.reserve(node_bytes * (cluster_count + 1));
    std::map<placement_cell_key, std::size_t, cell_less> unique;
    for (std::size_t n = 0; n < routes.size(); ++n) {
        const auto& row = routes[n];
        if (row.route != placement_route::cluster)
            continue;
        const auto key = member_key(poses, row, tile);
        unique.try_emplace(key, n);
    }
    memory.reserve(unique.size() * sizeof(selected_cell));
    std::vector<selected_cell> cells;
    cells.reserve(unique.size());
    for (const auto& [key, ordinal] : unique)
        cells.push_back({key, ordinal});
    std::ranges::sort(cells, [](const auto& first, const auto& second) {
        const auto layer = ordinal_compare(first.key.layer, second.key.layer);
        if (layer != 0)
            return layer < 0;
        return std::tuple{first.key.x, first.key.z, first.ordinal} <
               std::tuple{second.key.x, second.key.z, second.ordinal};
    });
    return cells;
}

std::optional<placement_roof_product> roofs_for(const scene_acquisition_result& acquired, bool strict,
                                                scene_acquisition_admission& shared) {
    auto roof = prepare_placement_roofs(acquired, {}, strict, &shared);
    if (auto* ready = std::get_if<placement_roof_product>(&roof))
        return std::move(*ready);
    auto& failed = *std::get_if<roof_prepare_result>(&roof);
    std::optional<refusal> detail;
    if (const auto& roof_issue = failed.reason()) {
        if (failed.out_of_memory())
            throw window_refused({status::out_of_memory, roof_issue->detail});
        detail = roof_issue->detail;
    }
    if (failed.capacity) {
        const auto& limit = filled(failed.capacity);
        const bool bytes = limit.limit == roof_capacity_limit::prepared_bytes;
        const auto capacity = refusal(reason::work_capacity_exceeded)
                                  .budget(bytes ? "MaxPreparedBytes" : "MaxPreparedFaces")
                                  .actual_count(count_value(limit.demand))
                                  .limit(count_value(limit.allowance));
        throw window_refused({status::capacity_exceeded, std::move(detail), capacity});
    }
    const auto state = failed.status();
    if (state == roof_prepare_status::capacity_exceeded && detail &&
        prism_coverage::is_validation_work_limit(*detail)) {
        const auto capacity = *detail;
        throw window_refused({status::capacity_exceeded, std::move(detail), capacity});
    }
    throw window_refused({state == roof_prepare_status::capacity_exceeded   ? status::capacity_exceeded
                          : state == roof_prepare_status::not_representable ? status::not_representable
                                                                            : status::invalid,
                          std::move(detail)});
}

struct prepared_cell {
    workspace memory;
    placement_cell_key key;
    std::shared_ptr<const scoped_scene> scene;
    std::vector<routed_placement> members;
    std::optional<placement_roof_product> roofs;
};

constexpr std::size_t prepared_cell_bytes = 640;
constexpr std::size_t window_bytes = 640;
constexpr std::size_t window_cell_bytes = 640;
constexpr std::size_t window_row_bytes = 320;

static_assert(!membership_byte_sizes::release_container_layout || sizeof(prepared_cell) <= prepared_cell_bytes);
static_assert(!membership_byte_sizes::release_container_layout || sizeof(placement_window) <= window_bytes);
static_assert(!membership_byte_sizes::release_container_layout || sizeof(placement_window_cell) <= window_cell_bytes);
static_assert(!membership_byte_sizes::release_container_layout || sizeof(placement_render_row) <= window_row_bytes);

struct scene_context {
    const open_map& document;
    const scene_acquisition_result& initial;
    const checked_placement_policy& policy;
    float tile;
};

prepared_cell prepare_cell(const scene_context& context, placement_cell_key key, scene_acquisition_admission& shared) {
    auto memory = shared.begin();
    auto acquired = acquire_placement_cell(context.document, *context.initial.scene, key, &shared).acquired;
    if (!acquired.scene)
        throw window_refused({acquired.status, std::move(acquired.detail), std::move(acquired.capacity)});
    prepared_cell cell{std::move(memory), key, acquired.scene, {}, {}};
    if (key.cohort == 1)
        cell.roofs = roofs_for(acquired, true, shared);
    const auto& product = cell.scene->product();
    auto routing = shared.begin();
    const auto routes = demand(route_checked_placements(*cell.scene, context.policy, &routing));
    const auto poses = product.transforms();
    const auto belongs = [&](const routed_placement& row) {
        return row.route == placement_route::cluster && row.layer->id == key.layer &&
               member_key(poses, row, context.tile) == key;
    };
    const auto members = static_cast<std::size_t>(std::ranges::count_if(routes, belongs));
    if (members == 0)
        throw window_refused(
            {status::invalid,
             refusal(reason::acquisition_contract_mismatch).layer_id(key.layer).field_path("Instances")});
    cell.memory.reserve(members * routed_placement_bytes);
    cell.members.reserve(members);
    static_cast<void>(std::ranges::copy_if(routes, std::back_inserter(cell.members), belongs));
    std::ranges::sort(cell.members, ordinal_less{}, [](const auto& row) { return row.placement->id; });
    return cell;
}

std::optional<std::size_t> roof_index(const std::optional<placement_roof_product>& roofs, const routed_placement& row) {
    if (!row.roof)
        return std::nullopt;
    if (const auto index = roofs ? roofs->index(row.placement->id) : std::nullopt; index)
        return index;
    throw window_refused({status::invalid, refusal(reason::reference_missing).placement_id(row.placement->id)});
}

digest256 cell_content_stamp(std::span<const placement_render_row> rows) {
    sha256_stream hash;
    constexpr std::string_view prefix = "kemap/placement-cell/2";
    hash.append(std::as_bytes(std::span(prefix)));
    for (const auto& row : rows)
        hash.append(row.stamp);
    return hash.digest();
}

std::vector<std::string_view> window_roof_ids(const effective_product& primary, std::span<const prepared_cell> cells,
                                              workspace& admission) {
    std::vector<std::string_view> ids;
    if (cells.empty())
        return ids;
    auto count = primary.roofs().intent.roofs.size();
    for (const auto& cell : cells)
        count += cell.scene->product().roofs().intent.roofs.size();
    admission.reserve(sizeof(std::string_view) * count);
    ids.reserve(count);
    const auto collect = [&ids](const effective_product& product) {
        for (const auto& roof : product.roofs().intent.roofs)
            ids.push_back(roof.id);
    };
    collect(primary);
    for (const auto& cell : cells)
        collect(cell.scene->product());
    std::ranges::sort(ids, ordinal_less{});
    return ids;
}

void add_cell_rows(placement_window& product, const prepared_cell& cell,
                   std::span<const std::string_view> window_roofs) {
    const auto& scene = *cell.scene;
    const auto poses = scene.product().transforms();
    for (const auto& member : cell.members) {
        const bool roof = std::ranges::binary_search(window_roofs, member.placement->id, ordinal_less{});
        auto row = demand(make_placement_row(scene.generation().assets().graph(),
                                             {*member.placement, placement_pose(poses, *member.placement), cell.key,
                                              roof_index(cell.roofs, member), roof}));
        product.rows.push_back(row);
    }
}

void finish_cell(placement_window& product, prepared_cell cell, float tile, workspace& admission, std::size_t first) {
    auto layer = product.layer_ids.find(cell.key.layer);
    if (layer == product.layer_ids.end()) {
        constexpr std::size_t layer_bytes = 80;
        static_assert(!membership_byte_sizes::release_container_layout ||
                      sizeof(std::string) + membership_byte_sizes::tree_links + 16 <= layer_bytes);
        admission.reserve(layer_bytes + cell.key.layer.size() + 1);
        layer = product.layer_ids.emplace(cell.key.layer).first;
    }
    cell.key.layer = *layer;
    auto rows = std::span(product.rows).subspan(first, cell.members.size());
    auto y = std::numeric_limits<std::int64_t>::max();
    for (auto& row : rows) {
        row.cell = cell.key;
        y = std::min(y, row.geometry.anchor.y);
    }
    auto domain = demand(placement_cell_domain(tile, cell.key, y));
    auto stamp = cell_content_stamp(rows);
    product.cells.push_back(
        {cell.key, domain, first, cell.members.size(), stamp, std::move(cell.scene), std::move(cell.roofs)});
}

} // namespace

placement_window_result prepare_placement_window(const open_map& document, const scene_acquisition_result& window,
                                                 placement_routing_policy policy,
                                                 scene_acquisition_admission* shared) noexcept {
    if (!window.scene || !window.witness.complete_for_scope)
        return {window.status, {}, window.detail, window.capacity};
    try {
        const auto& primary = *window.scene;
        const auto& product = primary.product();
        const auto tile = primary.generation().lease().picture().root->tile_size();
        std::optional<scene_acquisition_admission> isolated;
        if (!shared)
            shared = &isolated.emplace(primary.limits());
        auto admission = shared->begin();
        auto routing = shared->begin();
        const auto poses = product.transforms();
        auto cell_storage = shared->begin();
        std::vector<prepared_cell> cells;
        std::vector<routed_placement> routes;
        {
            auto policy_memory = shared->begin();
            const auto checked = demand(check_placement_policy(primary, policy, &policy_memory));
            routes = demand(route_checked_placements(primary, checked, &routing));
            const auto cluster_count = static_cast<std::size_t>(
                std::ranges::count(routes, placement_route::cluster, &routed_placement::route));
            if (cluster_count != 0) {
                auto selection = shared->begin();
                const auto keys = select_cells(tile, poses, routes, selection, cluster_count);
                const scene_context context{document, window, checked, tile};
                cell_storage.reserve(keys.size() * prepared_cell_bytes);
                cells.reserve(keys.size());
                for (const auto& key : keys)
                    cells.push_back(prepare_cell(context, key.key, *shared));
            }
        }

        admission.reserve(window_bytes + cells.size() * window_cell_bytes);
        auto result = std::make_unique<placement_window>();
        result->cells.reserve(cells.size());
        result->scene = window.scene;
        auto roof_index_memory = shared->begin();
        const auto window_roofs = window_roof_ids(product, cells, roof_index_memory);
        if (std::ranges::any_of(routes,
                                [](const auto& row) { return row.roof && row.route == placement_route::ordinary; }))
            result->roofs = roofs_for(window, false, *shared);
        auto rows =
            static_cast<std::size_t>(std::ranges::count(routes, placement_route::ordinary, &routed_placement::route));
        for (const auto& cell : cells)
            rows += cell.members.size();
        admission.reserve(rows * window_row_bytes);
        result->rows.reserve(rows);
        for (const auto& route : routes)
            if (route.route == placement_route::ordinary) {
                const bool roof =
                    route.roof || std::ranges::binary_search(window_roofs, route.placement->id, ordinal_less{});
                auto row = demand(
                    make_placement_row(primary.generation().assets().graph(), {*route.placement,
                                                                               placement_pose(poses, *route.placement),
                                                                               {},
                                                                               roof_index(result->roofs, route),
                                                                               roof}));
                result->rows.push_back(row);
            }
        auto first = result->rows.size();
        for (const auto& cell : cells)
            add_cell_rows(*result, cell, window_roofs);
        for (auto& cell : cells) {
            const auto count = cell.members.size();
            finish_cell(*result, std::move(cell), tile, admission, first);
            first += count;
        }
        result->ownership = admission.publish(admission.bytes());
        return {status::complete_for_scope, std::move(result), {}, {}};
    } catch (const std::bad_alloc&) {
        return {status::out_of_memory, {}, refusal(reason::out_of_memory), {}};
    } catch (window_refused& failed) {
        return {failed.failure.state, {}, std::move(failed.failure.detail), std::move(failed.failure.capacity)};
    } catch (const refusal_error& error) {
        if (error.detail.reason == reason::work_capacity_exceeded)
            return {status::capacity_exceeded, {}, error.detail, error.detail};
        return {status::invalid, {}, error.detail, {}};
    } catch (const std::length_error&) {
        return {status::out_of_memory, {}, refusal(reason::out_of_memory), {}};
    }
}

} // namespace khaoz::worlddata::map
