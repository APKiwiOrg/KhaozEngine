#include "window_placements.hpp"

#include "filled.hpp"
#include "membership_byte_sizes.hpp"
#include "placement_cell_scene.hpp"
#include "prism_peer_work.hpp"
#include "refusal_error.hpp"
#include "root_surfaces.hpp"
#include "scene_generation.hpp"
#include "window_bytes.hpp"

#include <algorithm>
#include <iterator>
#include <limits>
#include <map>
#include <set>
#include <tuple>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using status = window_status;
using reason = refusal_reason;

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
        throw window_refused(projected, std::move(*fail));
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

placement_roof_product roofs_for(const scene_acquisition_result& acquired, bool strict,
                                 scene_acquisition_admission& shared) {
    auto roof = prepare_placement_roofs(acquired, {}, strict, &shared);
    if (auto* ready = std::get_if<placement_roof_product>(&roof))
        return std::move(*ready);
    auto& failed = *std::get_if<roof_prepare_result>(&roof);
    std::optional<refusal> detail;
    if (const auto& roof_issue = failed.reason()) {
        if (failed.out_of_memory())
            throw window_refused(status::out_of_memory, roof_issue->detail);
        detail = roof_issue->detail;
    }
    if (failed.capacity) {
        const auto& limit = filled(failed.capacity);
        const bool bytes = limit.limit == roof_capacity_limit::prepared_bytes;
        const auto capacity = refusal(reason::work_capacity_exceeded)
                                  .budget(bytes ? "MaxPreparedBytes" : "MaxPreparedFaces")
                                  .actual_count(count_value(limit.demand))
                                  .limit(count_value(limit.allowance));
        throw window_refused(status::capacity_exceeded, std::move(detail), capacity);
    }
    const auto state = failed.status();
    if (state == roof_prepare_status::capacity_exceeded && detail &&
        prism_coverage::is_validation_work_limit(*detail)) {
        throw window_refused(status::capacity_exceeded, detail);
    }
    throw window_refused(state == roof_prepare_status::capacity_exceeded   ? status::capacity_exceeded
                         : state == roof_prepare_status::not_representable ? status::not_representable
                                                                           : status::invalid,
                         std::move(detail), {});
}

struct prepared_cell {
    workspace memory;
    placement_cell_key key;
    std::shared_ptr<const scoped_scene> scene;
    std::vector<routed_placement> members;
    std::optional<placement_roof_product> roofs;
};

prepared_cell prepare_cell(window_inputs& window, const checked_placement_policy& policy, placement_cell_key key) {
    auto& shared = window.ledger();
    auto memory = shared.begin();
    auto acquired = acquire_placement_cell(window.manifest(), *window.scene().scene, key, &shared).acquired;
    if (!acquired.scene)
        throw window_refused(window_status_of(acquired.status), std::move(acquired.detail),
                             std::move(acquired.capacity));
    prepared_cell cell{std::move(memory), key, acquired.scene, {}, {}};
    if (key.cohort == 1)
        cell.roofs = roofs_for(acquired, true, shared);
    const auto& product = cell.scene->product();
    auto routing = shared.begin();
    const auto routes = demand(route_checked_placements(*cell.scene, policy, &routing));
    const auto poses = product.transforms();
    const auto tile = window.generation()->lease().picture().root->tile_size();
    const auto belongs = [&](const routed_placement& row) {
        return row.route == placement_route::cluster && row.layer->id == key.layer &&
               member_key(poses, row, tile) == key;
    };
    const auto members = static_cast<std::size_t>(std::ranges::count_if(routes, belongs));
    if (members == 0)
        throw window_refused(
            status::invalid,
            refusal(reason::acquisition_contract_mismatch).layer_id(key.layer).field_path("Instances"));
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
    throw window_refused(status::invalid, refusal(reason::reference_missing).placement_id(row.placement->id));
}

std::optional<std::uint32_t> layer_number(std::span<const placement_layer_routing> layers,
                                          const placement_layer_routing* layer) noexcept {
    return layer == nullptr ? std::nullopt : std::optional(static_cast<std::uint32_t>(layer - layers.data()));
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

void add_cell_rows(window_placement_rows& product, const prepared_cell& cell,
                   std::span<const std::string_view> window_roofs, std::span<const placement_layer_routing> layers) {
    const auto& scene = *cell.scene;
    const auto poses = scene.product().transforms();
    const auto layer = layer_number(layers, cell.members.front().layer);
    for (const auto& member : cell.members) {
        const bool roof = std::ranges::binary_search(window_roofs, member.placement->id, ordinal_less{});
        auto row = demand(make_placement_row(scene.generation().assets().graph(),
                                             {*member.placement, placement_pose(poses, *member.placement), cell.key,
                                              roof_index(cell.roofs, member), roof}));
        row.layer = layer;
        product.rows.push_back(row);
    }
}

std::vector<weld_placement> weld_places(const prepared_cell& cell) {
    std::vector<weld_placement> places;
    if (!(cell.members.front().layer->weld_cell > 0))
        return places;
    places.reserve(cell.members.size());
    const auto poses = cell.scene->product().transforms();
    for (const auto& member : cell.members)
        places.push_back(demand(make_weld_placement(placement_pose(poses, *member.placement))));
    return places;
}

drawn_stamp stamp_cell(const prepared_cell& cell, const submission_anchor& anchor,
                       std::span<const placement_render_row> rows, std::span<const weld_placement> welds,
                       std::string_view policy) {
    const auto& graph = cell.scene->generation().assets().graph();
    cell_stamp_writer writer({anchor, cell.members.front().layer->weld_cell, policy, rows.size()});
    for (std::size_t at = 0; at < rows.size(); ++at) {
        const auto& row = rows[at];
        // The stamp of the row has already asked for the asset and its files.
        const auto& asset = *graph.find_asset(row.asset);
        const auto& tiers = asset.lod_resource_ids;
        const auto& tier = *graph.find_resource(tiers.empty() ? asset.mesh_resource_id : tiers.back());
        writer.add({row.id, row.asset, tier.declaration().reference.sha256, asset.source_units_to_metres,
                    row.geometry.anchor, row.geometry.matrix, welds.empty() ? std::nullopt : std::optional(welds[at])});
    }
    return writer.finish();
}

std::vector<drawn_stamp> stamp_outlines(const drawn_stamp& cell, std::span<const placement_render_row> rows) {
    std::vector<drawn_stamp> stamps;
    stamps.reserve(rows.size());
    for (const auto& row : rows)
        stamps.push_back(roof_outline_stamp(cell, row.id));
    return stamps;
}

void finish_cell(window_placement_rows& product, prepared_cell cell, std::size_t first, float tile,
                 std::string_view policy) {
    // The cells come layer by layer.
    if (product.layer_ids.empty() || product.layer_ids.back() != cell.key.layer) {
        product.charge.reserve(new_text_bytes(cell.key.layer.size()));
        product.layer_ids.emplace_back(cell.key.layer);
    }
    cell.key.layer = product.layer_ids.back();
    auto rows = std::span(product.rows).subspan(first, cell.members.size());
    auto y = std::numeric_limits<std::int64_t>::max();
    auto bounds = rows.front().geometry.bounds;
    for (auto& row : rows) {
        row.cell = cell.key;
        bounds = scene_union(bounds, row.geometry.bounds);
        y = std::min(y, row.geometry.anchor.y);
    }
    auto domain = demand(placement_cell_domain(tile, cell.key, y));
    auto welds = weld_places(cell);
    const auto stamp = stamp_cell(cell, domain.anchor, rows, welds, policy);
    auto outlines = cell.roofs ? stamp_outlines(stamp, rows) : std::vector<drawn_stamp>();
    product.charge.reserve(list_bytes(welds) + list_bytes(outlines));
    product.cells.push_back({cell.key, domain, first, cell.members.size(), bounds, std::move(welds),
                             std::move(outlines), stamp, std::move(cell.scene), std::move(cell.roofs)});
}

} // namespace

/// What the rows are made from.
struct window_placements::selection {
    explicit selection(const scene_acquisition_admission& ledger)
        : routing(ledger.begin()), choice(ledger.begin()), cell_storage(ledger.begin()) {}

    workspace routing;
    std::vector<routed_placement> routes;
    // The policy and the keys go with the last cell.
    workspace choice;
    checked_placement_policy policy;
    std::vector<selected_cell> keys;
    workspace cell_storage;
    std::vector<prepared_cell> cells;
};

window_placements::window_placements(const placement_routing_policy& policy) noexcept : policy_(policy) {}

window_placements::~window_placements() = default;

bool window_placements::joins(window_step step) const noexcept {
    return step != window_step::plant_inputs && step != window_step::plant_rows;
}

bool window_placements::advance(window_step step, window_inputs& window) try {
    switch (step) {
    case window_step::scene:
        window.acquire_window_scene();
        return true;
    case window_step::placement_cells:
        if (!selection_)
            select(window);
        else
            add_cell(window);
        if (selection_->cells.size() < selection_->keys.size())
            return false;
        // An empty list in braces would keep the memory.
        selection_->keys = std::vector<selected_cell>();
        selection_->policy = {};
        selection_->choice.release(selection_->choice.bytes());
        return true;
    case window_step::placements:
        make_rows(window);
        return true;
    case window_step::window_roofs:
        evaluate_roofs(window);
        return true;
    default:
        return true;
    }
} catch (const refusal_error& error) {
    const bool exceeded = error.detail.reason == reason::work_capacity_exceeded;
    throw window_refused(exceeded ? status::capacity_exceeded : status::invalid, error.detail);
}

void window_placements::discard() noexcept {
    selection_.reset();
    rows_.reset();
}

void window_placements::select(window_inputs& window) {
    const auto& scene = *window.scene().scene;
    const auto& ledger = window.ledger();
    selection_ = std::make_unique<selection>(ledger);
    auto& made = *selection_;
    made.policy = demand(check_placement_policy(scene, policy_, &made.choice));
    made.routes = demand(route_checked_placements(scene, made.policy, &made.routing));
    const auto clustered =
        static_cast<std::size_t>(std::ranges::count(made.routes, placement_route::cluster, &routed_placement::route));
    if (clustered == 0)
        return;
    const auto tile = scene.generation().lease().picture().root->tile_size();
    made.keys = select_cells(tile, scene.product().transforms(), made.routes, made.choice, clustered);
    made.cell_storage.reserve(made.keys.size() * sizeof(prepared_cell));
    made.cells.reserve(made.keys.size());
}

void window_placements::add_cell(window_inputs& window) {
    auto& cells = selection_->cells;
    cells.push_back(prepare_cell(window, selection_->policy, selection_->keys[cells.size()].key));
}

void window_placements::make_rows(window_inputs& window) {
    const auto& scene = *window.scene().scene;
    const auto& product = scene.product();
    auto& ledger = window.ledger();
    auto& [routing, routes, choice, policy, keys, cell_storage, cells] = *selection_;
    auto charge = ledger.begin();
    charge.reserve(sizeof(window_placement_rows) + cells.size() * sizeof(window_placement_cell));
    rows_ = std::make_unique<window_placement_rows>(window_placement_rows{std::move(charge)});
    auto& result = *rows_;
    result.cells.reserve(cells.size());
    std::size_t layers = 0;
    for (std::size_t n = 0; n < cells.size(); ++n)
        layers += n == 0 || cells[n].key.layer != cells[n - 1].key.layer ? 1 : 0;
    result.charge.reserve(layers * sizeof(std::string));
    result.layer_ids.reserve(layers);
    result.scene = window.scene().scene;
    auto roof_index_memory = ledger.begin();
    const auto window_roofs = window_roof_ids(product, cells, roof_index_memory);
    auto count =
        static_cast<std::size_t>(std::ranges::count(routes, placement_route::ordinary, &routed_placement::route));
    for (const auto& cell : cells)
        count += cell.members.size();
    result.charge.reserve(routes.size() * sizeof(placement_route));
    result.routes.reserve(routes.size());
    for (const auto& route : routes)
        result.routes.push_back(route.route);
    result.charge.reserve(count * sizeof(placement_render_row));
    result.rows.reserve(count);
    const auto poses = product.transforms();
    for (const auto& route : routes)
        if (route.route == placement_route::ordinary) {
            ordinary_roofs_ |= route.roof;
            const bool roof =
                route.roof || std::ranges::binary_search(window_roofs, route.placement->id, ordinal_less{});
            auto row =
                demand(make_placement_row(scene.generation().assets().graph(),
                                          {*route.placement, placement_pose(poses, *route.placement), {}, {}, roof}));
            row.layer = layer_number(policy_.layers, route.layer);
            result.rows.push_back(row);
        }
    auto first = result.rows.size();
    for (const auto& cell : cells)
        add_cell_rows(result, cell, window_roofs, policy_.layers);
    const auto tile = scene.generation().lease().picture().root->tile_size();
    for (auto& cell : cells) {
        const auto members = cell.members.size();
        finish_cell(result, std::move(cell), first, tile, policy_.digest);
        first += members;
    }
    selection_.reset();
}

void window_placements::evaluate_roofs(window_inputs& window) {
    if (!ordinary_roofs_)
        return;
    auto roofs = roofs_for(window.scene(), false, window.ledger());
    for (auto& row : rows_->rows)
        if (row.roof && !row.cell)
            row.roof_index = roofs.index(row.id);
    rows_->roofs = std::move(roofs);
}

} // namespace khaoz::worlddata::map
