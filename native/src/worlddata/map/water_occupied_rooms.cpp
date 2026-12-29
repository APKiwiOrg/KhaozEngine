#include "water_occupied_rooms.hpp"

#include "map_text.hpp"
#include "membership_prism.hpp"
#include "paint_clip.hpp"
#include "refusal_error.hpp"
#include "space_links.hpp"
#include "water_bounds_index.hpp"
#include "water_bounds_sweep.hpp"
#include "water_domain.hpp"

#include <algorithm>
#include <cstdint>
#include <map>
#include <set>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

const topology_record& space_row(const map_effective_view& view, record_ref ref) {
    const auto read = view.record(ref);
    if (read.record != nullptr && std::holds_alternative<space_record>(read.record->value))
        return *read.record;
    auto error = record_refusal(ref, read, "MapSpaceDoc");
    if (const auto& status = error.patch_status; status)
        error.detail.patch_status(static_cast<std::uint8_t>(*status));
    if (const auto& expected = error.expected_record_type; expected)
        error.detail.expected_record_type(*expected);
    reject(error.detail);
}

void require_storey(const membership_prism_storeys& storeys, const topology_record& record, const prism_domain& prism) {
    auto finding =
        refusal(reason::reference_missing).record_id(record.id).space_id(prism.space.id).subject_kind("storey");
    const auto id = prism.storey_id;
    if (!id)
        reject(finding.field_path("StoreyId"));
    finding.entity_id(*id);
    const auto* found = storeys.find(*id);
    if (found == nullptr)
        reject(finding.field_path("StoreyId"));
    const auto& storey = *found;
    if (storey.version == 1 && prism.instance_id && storey.instance.value_or("") == *prism.instance_id)
        return;

    if (prism.instance_id)
        finding.instance_id(*prism.instance_id);

    finding.resolution_status(2);
    if (storey.version != 1) {
        finding.reason = reason::schema_payload_version_unsupported;
        reject(finding.field_path("Storey.PayloadVersion")
                   .actual_version(storey.version)
                   .supported_versions(refusal_versions(1)));
    }
    finding.reason = reason::authored_ownership_mismatch;
    if (storey.instance)
        finding.actual_text(*storey.instance);
    reject(finding.field_path("Storey.InstanceId"));
}

water_domain_shape take_domain(water_domain_result result) {
    if (auto* shape = std::get_if<water_domain_shape>(&result))
        return std::move(*shape);
    reject(std::get<water_domain_failure>(result).findings.front());
}

std::int64_t quantum(exact_value value) {
    exact_value unit, scaled;
    if (exact_value::make(pose_quantum, 1, unit) != exact_status::ok ||
        value.multiply(unit, scaled) != exact_status::ok || scaled.denominator() != 1)
        throw paint::precision_error{};
    return scaled.numerator();
}

water_domain_shape room_domain(const fp::FpScope& scope, const map_effective_view& view, const topology_record& row,
                               const prism_domain& prism, const resource_pose* pose) {
    if (auto failure = prism_payload_refusal(row.id, prism))
        reject(failure->space_id(prism.space.id));
    const auto cost = prism_vertex_count(prism.footprint);
    if (cost > static_cast<std::size_t>(view.scope.limits.inspected_faces))
        reject(refusal(reason::work_capacity_exceeded)
                   .record_id(row.id)
                   .space_id(prism.space.id)
                   .budget("MaxInspectedFaces")
                   .actual_count(static_cast<std::int64_t>(cost))
                   .limit(view.scope.limits.inspected_faces));
    auto& memory = *std::pmr::new_delete_resource();
    water_pair_budget local_pairs;
    auto local = take_domain(compile_water_domain(scope, prism.footprint, nullptr, local_pairs, memory));
    if (pose == nullptr)
        return local;
    std::vector<std::vector<lattice_address>> placed;
    placed.reserve(local.pieces.size());
    for (const auto& piece : local.pieces) {
        auto& ring = placed.emplace_back();
        ring.reserve(piece.ring().size());
        for (const auto& point : piece.ring()) {
            const auto world = paint::take(pose->xz(scope, point));
            ring.push_back({quantum(world.x), quantum(world.z), 1});
        }
    }
    std::vector<water_ring> rings;
    rings.reserve(placed.size());
    for (const auto& ring : placed)
        rings.emplace_back(ring);
    static constexpr lattice_frame world_frame{
        {1, static_cast<std::int32_t>(pose_quantum)}, {1, 1}, row_direction::positive_z};
    water_pair_budget placed_pairs;
    return take_domain(compile_water_domain(scope, {world_frame, {}, rings}, nullptr, placed_pairs, memory));
}

std::pair<exact_value, exact_value> room_heights(const fp::FpScope& scope, const topology_record& row,
                                                 const prism_domain& prism, const resource_pose* pose) {
    exact_value low, high;
    if (exact_value::from_single(prism.lower_y, low) != exact_status::ok ||
        exact_value::from_single(prism.upper_y, high) != exact_status::ok)
        throw paint::precision_error{};
    if (pose != nullptr) {
        low = paint::take(pose->height(scope, low));
        high = paint::take(pose->height(scope, high));
    }
    if (low >= high)
        reject(refusal(reason::space_prism_separation_invalid)
                   .record_id(row.id)
                   .space_id(prism.space.id)
                   .field_path("UpperY")
                   .minimum_number(low.to_double(scope))
                   .maximum_number(high.to_double(scope)));
    return {low, high};
}

water_geometry::bounds extent(paint::arithmetic& math, std::span<const wide_xz> polygon) {
    const auto box = paint::polygon_bounds(math, polygon);
    return {box.minimum, box.maximum};
}

struct room_walk {
    const topology_record* row;
    const topology_record* space;
    std::string_view owner;
    std::size_t depth;
    std::size_t next = 0;
};

bool same_ref(const std::optional<record_ref>& first, record_ref second) {
    return first && first->id == second.id && first->anchor == second.anchor;
}

std::vector<const topology_record*> ordered_by_id(std::span<const topology_record* const> rows) {
    // GCC 15 reports a false -Wfree-nonheap-object when the range constructor is inlined into its caller.
    std::vector<const topology_record*> ordered;
    ordered.insert(ordered.end(), rows.begin(), rows.end());
    std::ranges::sort(ordered, [](const auto* a, const auto* b) { return ordinal_compare(a->id, b->id) < 0; });
    return ordered;
}

class rooms {
  public:
    rooms(const fp::FpScope& scope, const map_effective_view& view, water_occupied_storage& storage,
          water_occupied_collector& raw, std::span<const topology_record* const> prisms, water_pair_budget& pairs)
        : scope_(scope), view_(view), storage_(storage), raw_(raw), prisms_(prisms), pairs_(pairs),
          storeys_(view, prisms, prisms.size()) {}

    void run() {
        for (const auto* root : ordered_by_id(prisms_)) {
            push(*root, 0);
            while (!pending_.empty()) {
                auto& top = pending_.back();
                if (top.next < prisms_.size()) {
                    const auto* candidate = prisms_[top.next++];
                    const auto& parent = space_row(view_, std::get<prism_domain>(candidate->value).space);
                    if (water_space_owner(view_, parent) == top.owner)
                        push(*candidate, top.depth + 1);
                    continue;
                }
                add_room(top);
                done_.insert(top.row->id);
                visiting_.erase(top.row->id);
                pending_.pop_back();
            }
        }
    }

  private:
    void push(const topology_record& row, std::size_t depth) {
        if (done_.contains(row.id))
            return;
        const auto& prism = std::get<prism_domain>(row.value);
        if (depth > static_cast<std::size_t>(view_.scope.limits.record_depth))
            reject(refusal(reason::work_capacity_exceeded)
                       .record_id(row.id)
                       .space_id(prism.space.id)
                       .budget("MaxRecordDepth")
                       .actual_count(static_cast<std::int64_t>(depth))
                       .limit(view_.scope.limits.record_depth));
        if (!visiting_.insert(row.id).second)
            reject(refusal(reason::space_prism_parent_cycle)
                       .record_id(row.id)
                       .space_id(prism.space.id)
                       .related_record_id(prism.parent.id));
        require_storey(storeys_, row, prism);
        const auto& space = space_row(view_, prism.space);
        const auto& parent = space_row(view_, prism.parent);
        const auto owner = water_space_owner(view_, parent);
        const auto& desc = std::get<space_record>(space.value);
        if (desc.kind != space_kind::room || !same_ref(desc.parent, prism.parent)) {
            const auto mismatch = desc.kind != space_kind::room;
            auto problem = refusal(mismatch ? reason::reference_kind_mismatch : reason::space_prism_parent_mismatch)
                               .record_id(row.id)
                               .space_id(space.id)
                               .related_record_id(prism.parent.id)
                               .field_path(mismatch ? "Kind" : "Parent");
            if (mismatch)
                problem.enum_type("MapSpaceKind").actual_integer(static_cast<std::int64_t>(desc.kind));
            reject(problem);
        }
        pending_.push_back({&row, &space, owner, depth});
    }

    void add_room(const room_walk& top) {
        const auto& prism = std::get<prism_domain>(top.row->value);
        const auto* witnessed = view_.record_witness(top.row->id);
        const auto pose = witnessed != nullptr ? pose_for(witnessed->pose) : std::nullopt;
        auto domain = room_domain(scope_, view_, *top.row, prism, pose_ptr(pose));
        const auto [lower, upper] = room_heights(scope_, *top.row, prism, pose_ptr(pose));
        const auto lo = water_occupied_boundary(storage_, view_, top.row->id, "prism-lower");
        const auto hi = water_occupied_boundary(storage_, view_, top.row->id, "prism-upper");
        const auto owner = water_space_owner(view_, *top.space);
        const auto matching = raw_.for_space(top.owner);
        if (matching.empty())
            return;
        std::optional<scene_acquisition_admission::workspace> index_work;
        if (auto* work = raw_.workspace()) {
            index_work.emplace(work->subscope());
            index_work->reserve(8U * matching.size() + 160U * domain.pieces.size());
        }
        const std::vector selected(matching.begin(), matching.end());
        std::vector<water_geometry::bounds> bounds;
        bounds.reserve(domain.pieces.size());
        for (auto& piece : domain.pieces) {
            static_cast<void>(piece.convex_parts(scope_, pairs_));
            bounds.push_back({wide_xz::from(piece.extent().minimum), wide_xz::from(piece.extent().maximum)});
        }

        const water_bounds_index near(bounds, index_work ? &*index_work : nullptr);
        paint::arithmetic math(*std::pmr::new_delete_resource());
        const auto parts = raw_.parts();
        for (auto index : selected) {
            const auto& parent = parts[static_cast<std::ptrdiff_t>(index)];
            const auto box = extent(math, parent.polygon);
            for (const auto i : near.overlapping(box))
                for (const auto& part : domain.pieces[i].convex_parts(scope_, pairs_))
                    if (water_geometry::overlaps(math, box, part.extent))
                        intersect_water_room(raw_, parent, {owner, prism.parent, {lo, lower}, {hi, upper}, part.ring},
                                             pairs_);
        }
    }

    const fp::FpScope& scope_;
    const map_effective_view& view_;
    water_occupied_storage& storage_;
    water_occupied_collector& raw_;
    std::span<const topology_record* const> prisms_;
    water_pair_budget& pairs_;
    membership_prism_storeys storeys_;
    std::set<std::string_view, ordinal_less> visiting_, done_;
    std::vector<room_walk> pending_;
};

bool ancestor(const map_effective_view& view, const topology_record& start, std::string_view owner) {
    std::set<std::string_view, ordinal_less> visited;
    std::vector<const topology_record*> ancestors;
    auto* row = &start;
    for (;;) {
        if (!visited.insert(row->id).second)
            reject(refusal(reason::space_parent_cycle).space_id(row->id));
        const auto& space = std::get<space_record>(row->value);
        if (!space.parent)
            break;
        row = &space_row(view, *space.parent);
        ancestors.push_back(row);
    }
    return std::ranges::any_of(ancestors,
                               [&](const auto* parent) { return water_space_owner(view, *parent) == owner; });
}

} // namespace

std::string_view water_space_owner(const map_effective_view& view, const topology_record& space) {
    std::set<std::string_view, ordinal_less> visited;
    const auto* row = &space;
    for (;;) {
        const auto& desc = std::get<space_record>(row->value);
        if (!desc.alias_of)
            return row->id;
        if (!visited.insert(row->id).second)
            reject(refusal(reason::space_alias_cycle).space_id(row->id));
        row = &space_row(view, *desc.alias_of);
    }
}

membership_boundary_identity water_occupied_boundary(water_occupied_storage& storage, const map_effective_view& view,
                                                     std::string_view owner, std::string_view role) {
    const auto id = std::pair(owner, role);
    if (const auto found = storage.digests->find(id); found != storage.digests->end())
        return {owner, role, found->second.text};
    auto calculated = occupied_boundary(view, owner, role);
    if (const auto* failure = std::get_if<membership_cold_failure>(&calculated)) {
        require_memory(*failure);
        if (const auto& problem = failure->reason(); problem)
            reject(problem->detail);
        throw paint::precision_error{};
    }
    const auto saved = storage.digests->try_emplace(id, std::move(std::get<std::string>(calculated))).first;
    return {owner, role, saved->second.text};
}

bool water_space_ancestor(const map_effective_view& view, water_space_relation relation) {
    for (const auto& entry : view.records) {
        if (entry.reference.id != relation.child)
            continue;
        const auto found = view.record(entry.reference);
        if (found.record != nullptr && std::holds_alternative<space_record>(found.record->value))
            return ancestor(view, *found.record, relation.ancestor);
    }
    reject(refusal(reason::reference_missing).space_id(relation.child));
}

water_domain_shape prepare_water_prism_domain(const fp::FpScope& scope, const map_effective_view& view,
                                              const topology_record& record) {
    const auto* witnessed = view.record_witness(record.id);
    const auto pose = witnessed != nullptr ? pose_for(witnessed->pose) : std::nullopt;
    return room_domain(scope, view, record, std::get<prism_domain>(record.value), pose_ptr(pose));
}

void prepare_water_rooms(const fp::FpScope& scope, const map_effective_view& view, water_occupied_storage& storage,
                         water_occupied_collector& raw, std::span<const topology_record* const> prisms,
                         water_pair_budget& pairs) {
    rooms(scope, view, storage, raw, prisms, pairs).run();
}

std::vector<water_occupied_part> finish_water_partitions(const map_effective_view& view,
                                                         water_occupied_storage& storage,
                                                         const water_occupied_collector& raw,
                                                         const space_refinement_limits& limits,
                                                         const membership_rect& area, water_pair_budget& pairs) {
    auto& memory = *std::pmr::new_delete_resource();
    paint::arithmetic math(memory);
    std::map<std::string_view, const topology_record*, ordinal_less> spaces;
    for (const auto& record : view.records) {
        const auto found = view.record(record.reference);
        if (found.record != nullptr && std::holds_alternative<space_record>(found.record->value))
            spaces.try_emplace(found.record->id, found.record);
    }
    std::map<std::pair<std::string_view, std::string_view>, bool> ancestry;
    const auto is_ancestor = [&](std::string_view possible, std::string_view child) {
        const auto [at, added] = ancestry.try_emplace({possible, child}, false);
        if (added) {
            const auto row = spaces.find(child);
            if (row == spaces.end())
                reject(refusal(reason::reference_missing).space_id(child));
            at->second = ancestor(view, *row->second, possible);
        }
        return at->second;
    };

    auto input = raw.parts();
    const auto part_at = [&](std::size_t index) -> const water_occupied_part& {
        return input[static_cast<std::ptrdiff_t>(index)];
    };
    std::vector<water_geometry::bounds> boxes;
    boxes.reserve(input.size());
    for (const auto& part : input)
        boxes.push_back(extent(math, part.polygon));
    std::vector<std::vector<std::size_t>> children(input.size());
    static_cast<void>(visit_water_bound_pairs(boxes, pairs, memory, [&](auto a, auto b) {
        if (part_at(a).space != part_at(b).space) {
            if (is_ancestor(part_at(a).space, part_at(b).space))
                children[a].push_back(b);
            if (is_ancestor(part_at(b).space, part_at(a).space))
                children[b].push_back(a);
        }
        return false;
    }));

    water_occupied_collector result(storage.exact(), limits, storage.workspace(), raw.clips());
    for (std::size_t index = 0; index < input.size(); ++index) {
        auto& cuts = children[index];
        std::vector<std::pair<std::size_t, std::size_t>> order;
        order.reserve(cuts.size());
        for (std::size_t i = 0; i < cuts.size(); ++i)
            order.emplace_back(cuts[i], i);
        std::ranges::sort(order, [&](auto a, auto b) {
            const auto& first = part_at(a.first);
            const auto& second = part_at(b.first);
            if (const auto ids = ordinal_compare(first.space, second.space); ids != 0)
                return ids < 0;
            const auto vertex = math.compare(first.polygon.front(), second.polygon.front());
            return vertex == 0 ? a.second < b.second : vertex < 0;
        });
        std::span<const water_occupied_part> pieces{&part_at(index), 1};
        std::unique_ptr<scene_acquisition_admission::workspace> working_charge;
        std::unique_ptr<water_exact_storage> working;
        std::vector<water_occupied_part> owned;
        for (auto [cut, rank] : order) {
            auto charge =
                storage.workspace()
                    ? std::make_unique<scene_acquisition_admission::workspace>(storage.workspace()->subscope())
                    : nullptr;
            auto local = std::make_unique<water_exact_storage>(memory, charge.get());
            water_occupied_collector next(*local, limits, charge.get(), raw.clips());
            for (const auto& part : pieces)
                carve_water_part(next, part, part_at(cut), pairs);
            owned = std::move(next).take(charge.get());
            pieces = owned;
            working = std::move(local);
            working_charge = std::move(charge);
        }
        for (const auto& part : pieces)
            result.append({part.space, part.lower, part.upper, {}, part.path, part.parent}, part.polygon);
    }
    const water_geometry::bounds rectangle{wide_xz::from(area.minimum), wide_xz::from(area.maximum)};
    auto output = std::move(result).take(storage.workspace());
    for (auto& part : output) {
        paint::polygon points(&memory);
        const auto clipped = water_geometry::clip_to_rect(storage.exact(), part.polygon, rectangle);
        points.assign(clipped.begin(), clipped.end());
        paint::normalize(math, points);
        part.polygon.assign(points.begin(), points.end());
    }
    std::erase_if(output, [](const auto& part) { return part.polygon.empty(); });
    return output;
}

} // namespace khaoz::worlddata::map
