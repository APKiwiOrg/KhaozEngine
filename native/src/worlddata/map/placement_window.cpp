#include "placement_window.hpp"

#include "common/fp_scope.hpp"
#include "filled.hpp"
#include "normal_form.hpp"
#include "root_surfaces.hpp"
#include "scene_generation.hpp"

#include <algorithm>
#include <exception>
#include <limits>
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

class inventory_admission {
  public:
    inventory_admission(const scene_acquisition_limits& limits, placement_scene_usage& usage) noexcept
        : limits_(limits), usage_(usage) {}

    void reserve(std::uint64_t bytes, placement_scene_usage& charged) const {
        const auto limit = static_cast<std::uint64_t>(limits_.demand.prepared_bytes);
        const auto used = charged.retained_bytes;
        if (bytes > limit - std::min(limit, used)) {
            const auto detail =
                refusal(reason::work_capacity_exceeded)
                    .budget("MaxPreparedBytes")
                    .actual_count(count_value(used + std::min(bytes, std::numeric_limits<std::uint64_t>::max() - used)))
                    .limit(limits_.demand.prepared_bytes);
            throw window_refused({status::capacity_exceeded, detail, detail});
        }
        charged.retained_bytes += bytes;
    }

    void reserve(std::uint64_t bytes) { reserve(bytes, usage_); }

    [[nodiscard]] roof_scene_limits available(const placement_scene_usage& charged) const noexcept {
        const auto limit = static_cast<std::uint64_t>(limits_.demand.prepared_bytes);
        return {limit - std::min(limit, charged.retained_bytes), static_cast<std::uint64_t>(limits_.prepared_faces)};
    }

    [[nodiscard]] const scene_acquisition_limits& limits() const noexcept { return limits_; }
    [[nodiscard]] placement_scene_usage used() const noexcept { return usage_; }

    void scopes(std::int32_t count) noexcept { usage_.patch_scopes += count; }

  private:
    const scene_acquisition_limits& limits_;
    placement_scene_usage& usage_;
};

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

placement_cell_key member_key(const effective_annotation_frames& poses, const routed_placement& row, float tile) {
    const auto pose = placement_pose(poses, *row.placement);
    return demand(placement_cell_for(row.layer->id, {pose.x, pose.z}, tile, row.roof));
}

std::vector<selected_cell> select_cells(const effective_annotation_frames& poses,
                                        std::span<const routed_placement> routes, float tile) {
    std::set<placement_cell_key, cell_less> unique;
    std::vector<selected_cell> cells;
    for (std::size_t n = 0; n < routes.size(); ++n) {
        const auto& row = routes[n];
        if (row.route != placement_route::cluster)
            continue;
        const auto key = member_key(poses, row, tile);
        if (unique.insert(key).second)
            cells.push_back({key, n});
    }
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
                                                const inventory_admission& admission, placement_scene_usage held) {
    auto roof = prepare_placement_roofs(acquired, admission.available(held), strict);
    if (auto* ready = std::get_if<placement_roof_product>(&roof))
        return std::move(*ready);
    auto& failed = *std::get_if<roof_prepare_result>(&roof);
    if (failed.out_of_memory())
        throw window_refused({status::out_of_memory, failed.reason()->detail});
    std::optional<refusal> detail;
    if (failed.reason())
        detail = failed.reason()->detail;
    if (failed.capacity) {
        const auto& limit = filled(failed.capacity);
        const bool bytes = limit.limit == roof_capacity_limit::prepared_bytes;
        const auto prior = bytes ? held.retained_bytes : 0;
        const auto capacity = refusal(reason::work_capacity_exceeded)
                                  .budget(bytes ? "MaxPreparedBytes" : "MaxPreparedFaces")
                                  .actual_count(count_value(prior + limit.demand))
                                  .limit(count_value(prior + limit.allowance));
        throw window_refused({status::capacity_exceeded, std::move(detail), capacity});
    }
    const auto state = failed.status();
    throw window_refused({state == roof_prepare_status::capacity_exceeded   ? status::capacity_exceeded
                          : state == roof_prepare_status::not_representable ? status::not_representable
                                                                            : status::invalid,
                          std::move(detail)});
}

struct prepared_cell {
    placement_cell_key key;
    scene_acquisition_result acquired;
    std::vector<routed_placement> members;
    std::optional<placement_roof_product> roofs;
};

struct scene_context {
    const open_map& document;
    const scene_acquisition_result& initial;
    placement_routing_policy policy;
    float tile;
};

std::uint64_t cluster_assets(placement_routing_policy policy) noexcept {
    std::uint64_t count = 0;
    for (const auto& layer : policy.layers)
        if (layer.clustered)
            count += layer.assets.size();
    return count;
}

prepared_cell prepare_cell(const scene_context& context, placement_cell_key key, inventory_admission& admission) {
    auto held = admission.used();
    admission.reserve(512, held);
    auto taken = acquire_placement_cell(context.document, *context.initial.scene, key, held);
    auto& acquired = taken.acquired;
    admission.scopes(acquired.work.patch_scopes);
    if (!acquired.scene)
        throw window_refused({acquired.status, std::move(acquired.detail), std::move(acquired.capacity)});
    prepared_cell cell{key, std::move(acquired), {}, {}};
    admission.reserve(cell.acquired.work.retained_bytes, held);
    if (key.cohort == 1) {
        cell.roofs = roofs_for(cell.acquired, true, admission, held);
        admission.reserve(filled(cell.roofs).counts.header.bytes, held);
    }
    const auto& product = cell.acquired.scene->product();
    const auto placements = product.seating().placements.size();
    const auto roofs = product.roofs().intent.roofs.size();
    admission.reserve(512 + 192 * placements + 64 * roofs + 256 * cluster_assets(context.policy), held);
    const auto routes = demand(route_placements(*cell.acquired.scene, context.policy));
    const effective_annotation_frames poses(product.transforms());
    for (const auto& row : routes)
        if (row.route == placement_route::cluster && row.layer->id == key.layer &&
            member_key(poses, row, context.tile) == key)
            cell.members.push_back(row);
    std::ranges::sort(cell.members, ordinal_less{}, [](const auto& row) { return row.placement->id; });
    if (cell.members.empty())
        throw window_refused(
            {status::invalid,
             refusal(reason::acquisition_contract_mismatch).layer_id(key.layer).field_path("Instances")});
    admission.reserve(32 * cell.members.size(), held);
    const auto roof_bytes = cell.roofs ? cell.roofs->counts.header.bytes : 0;
    admission.reserve(256 + 64 * (placements + roofs) + 32 * cell.members.size() + cell.acquired.work.retained_bytes +
                      roof_bytes);
    return cell;
}

std::optional<std::size_t> roof_index(const std::optional<placement_roof_product>& roofs, const routed_placement& row) {
    if (!row.roof)
        return std::nullopt;
    if (const auto index = roofs ? roofs->index(row.placement->id) : std::nullopt; index)
        return index;
    throw window_refused({status::invalid, refusal(reason::reference_missing).placement_id(row.placement->id)});
}

std::string cell_content_stamp(std::span<const placement_render_row> rows) {
    const fp::FpScope fp;
    sha256_stream hash;
    std::string buffer;
    form_writer writer(fp, buffer, member_order::written, hash);
    writer.array([&] {
        writer.text("kemap/placement-cell/1");
        for (const auto& row : rows)
            writer.text(row.stamp);
    });
    writer.flush();
    return hex_text(hash.digest());
}

std::vector<std::string_view> window_roof_ids(const effective_product& primary, std::span<const prepared_cell> cells,
                                              inventory_admission& admission) {
    std::vector<std::string_view> ids;
    if (cells.empty())
        return ids;
    auto count = primary.roofs().intent.roofs.size();
    for (const auto& cell : cells)
        count += cell.acquired.scene->product().roofs().intent.roofs.size();
    admission.reserve(sizeof(std::string_view) * count);
    ids.reserve(count);
    const auto collect = [&ids](const effective_product& product) {
        for (const auto& roof : product.roofs().intent.roofs)
            ids.push_back(roof.id);
    };
    collect(primary);
    for (const auto& cell : cells)
        collect(cell.acquired.scene->product());
    std::ranges::sort(ids, ordinal_less{});
    return ids;
}

void add_cell(placement_window& product, prepared_cell cell, float tile, inventory_admission& admission,
              std::span<const std::string_view> window_roofs) {
    const auto first = product.rows.size();
    cell.key.layer = *product.layer_ids.emplace(cell.key.layer).first;
    const auto& scene = *cell.acquired.scene;
    const effective_annotation_frames poses(scene.product().transforms());
    auto y = std::numeric_limits<std::int64_t>::max();
    for (const auto& member : cell.members) {
        admission.reserve(256);
        auto row = demand(make_placement_row(
            scene.generation().assets().graph(),
            {*member.placement, placement_pose(poses, *member.placement), cell.key, roof_index(cell.roofs, member)}));
        row.roof = std::ranges::binary_search(window_roofs, row.id, ordinal_less{});
        y = std::min(y, row.geometry.anchor.y);
        product.rows.push_back(std::move(row));
    }
    auto domain = demand(placement_cell_domain(tile, cell.key, y));
    auto stamp = cell_content_stamp(std::span(product.rows).subspan(first));
    product.cells.push_back({cell.key, domain, first, cell.members.size(), std::move(stamp),
                             std::move(cell.acquired.scene), std::move(cell.roofs)});
}

} // namespace

placement_window_result prepare_placement_window(const open_map& document, const scene_acquisition_result& window,
                                                 placement_routing_policy policy,
                                                 placement_scene_usage usage) noexcept {
    if (!window.scene || !window.witness.complete_for_scope)
        return {window.status, {}, window.detail, window.capacity, usage};
    const auto initial_bytes = usage.retained_bytes;
    try {
        const auto& primary = *window.scene;
        const auto& product = primary.product();
        const auto tile = primary.generation().lease().picture().root->tile_size();
        inventory_admission admission(primary.limits(), usage);
        const effective_annotation_frames poses(product.transforms());
        const auto routes = demand(route_placements(primary, policy));
        auto witness_workspace = usage;
        // Managed routing opens its witness buffer before selecting cells.
        admission.reserve(256, witness_workspace);
        const auto cluster_count =
            static_cast<std::size_t>(std::ranges::count(routes, placement_route::cluster, &routed_placement::route));
        std::vector<prepared_cell> cells;
        if (cluster_count != 0) {
            const auto roofs = product.roofs().intent.roofs.size();
            const auto layers = static_cast<std::size_t>(
                std::ranges::count_if(policy.layers, [](const auto& layer) { return layer.clustered; }));
            const auto discovery = 512 + 128 * cluster_count + 64 * roofs + 8 * layers;
            admission.reserve(discovery);
            const auto keys = select_cells(poses, routes, tile);
            const scene_context context{document, window, policy, tile};
            cells.reserve(keys.size());
            for (const auto& key : keys)
                cells.push_back(prepare_cell(context, key.key, admission));
            usage.retained_bytes -= discovery;
            admission.reserve(128 + 64 * cells.size());
        }

        auto result = std::make_unique<placement_window>();
        result->scene = window.scene;
        const auto window_roofs = window_roof_ids(product, cells, admission);
        if (std::ranges::any_of(routes,
                                [](const auto& row) { return row.roof && row.route == placement_route::ordinary; }))
            result->roofs = roofs_for(window, false, admission, usage);
        for (const auto& route : routes)
            if (route.route == placement_route::ordinary) {
                admission.reserve(256);
                auto row = demand(make_placement_row(
                    primary.generation().assets().graph(),
                    {*route.placement, placement_pose(poses, *route.placement), {}, roof_index(result->roofs, route)}));
                row.roof = row.roof || std::ranges::binary_search(window_roofs, row.id, ordinal_less{});
                result->rows.push_back(std::move(row));
            }
        for (auto& cell : cells)
            add_cell(*result, std::move(cell), tile, admission, window_roofs);
        usage.retained_bytes -= sizeof(std::string_view) * window_roofs.size();
        return {status::complete_for_scope, std::move(result), {}, {}, usage};
    } catch (const std::bad_alloc&) {
        usage.retained_bytes = initial_bytes;
        return {status::out_of_memory, {}, refusal(reason::out_of_memory), {}, usage};
    } catch (window_refused& failed) {
        usage.retained_bytes = initial_bytes;
        return {failed.failure.state, {}, std::move(failed.failure.detail), std::move(failed.failure.capacity), usage};
    } catch (const std::length_error&) {
        usage.retained_bytes = initial_bytes;
        return {status::out_of_memory, {}, refusal(reason::out_of_memory), {}, usage};
    }
}

} // namespace khaoz::worlddata::map
