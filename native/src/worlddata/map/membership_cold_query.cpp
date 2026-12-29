#include "membership_cold_query.hpp"
#include "common/fp_scope.hpp"
#include "filled.hpp"

#include "map_text.hpp"
#include "membership_cold_geometry.hpp"
#include "membership_patch_geometry.hpp"
#include "space_geometry.hpp"
#include "space_links.hpp"

#include <algorithm>
#include <cmath>
#include <functional>
#include <iterator>
#include <new>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using enum membership_status;
const membership_cold_failure missing{missing_geometry, {}};
const membership_cold_failure precision{not_representable, {}};
const membership_cold_failure capacity{capacity_exceeded, {}};

space_refusal incomplete_acquisition(const map_effective_view& view) noexcept {
    space_refusal reason{refusal_reason::acquisition_incomplete};
    const auto unavailable = std::ranges::find(view.unavailable, "patch", &space_unavailable::what);
    if (unavailable != view.unavailable.end()) {
        reason.detail.patch(unavailable->key);
        reason.patch_status = unavailable->status;
    } else {
        const auto read = std::ranges::find_if(view.reads, [](const auto& row) {
            return row.status != surface_patch_status::present && row.status != surface_patch_status::known_empty;
        });
        if (read != view.reads.end()) {
            reason.detail.patch(read->key);
            reason.patch_status = read->status;
        }
    }
    return reason;
}

membership_cold_failure missing_bound(std::string_view id) noexcept {
    space_refusal reason{refusal_reason::space_coverage_missing_bound};
    reason.detail.record_id(id);
    return {missing_geometry, reason};
}

std::size_t space_for(const membership_cold_view& source, record_ref reference) {
    const auto* record = cold_value(cold_record(source.indexed(), reference, "MapSpaceDoc"));
    const auto index = source.spaces().find(record->id);
    if (index == no_space)
        throw missing;
    return index;
}

class cold_kernel_input {
  public:
    cold_kernel_input(const fp::FpScope& fp, const membership_cold_view& input, const membership_cold_plan& plan,
                      const membership_bound_context& context, exact_xz point, std::optional<exact_value> y,
                      membership_cold_scratch& scratch)
        : fp_(fp), input_(input), plan_(plan), context_(context), point_(point), y_(y), scratch_(scratch) {}

    membership_status status() const noexcept { return resolved; }
    std::size_t portal_count() const noexcept { return plan_.portals.size(); }
    std::size_t candidate_count() const noexcept { return plan_.candidates.size(); }
    std::size_t prism_count() const noexcept { return input_.prisms().size(); }
    std::size_t max_depth() const noexcept {
        return static_cast<std::size_t>(input_.source().scope.limits.record_depth);
    }
    bool prune_ancestors() const noexcept { return input_.source().has_effective_context; }

    std::size_t owner(std::size_t space) const {
        if (const auto cached = input_.spaces()[space].owner; cached != no_space)
            return cached;
        const auto chain = get_chain(space, space_link::alias);
        return input_.spaces().find(chain.back()->id);
    }

    void require_lineage(std::size_t space) const {
        if (!input_.spaces()[space].parent_valid)
            static_cast<void>(get_chain(space, space_link::parent));
    }

    std::size_t parent(std::size_t space) const {
        const auto& row = std::get<space_record>(input_.spaces()[space].record->value);
        return row.parent ? space_for(input_, *row.parent) : no_space;
    }

    std::size_t target(std::size_t index) const {
        const auto& row = std::get<space_record>(input_.spaces()[index].record->value);
        return row.alias_of ? space_for(input_, *row.alias_of) : index;
    }

    bool before_space(std::size_t a, std::size_t b) const noexcept { return a < b; }
    bool cut_path_valid(std::size_t space) const noexcept {
        return input_.spaces()[space].parent_valid && input_.spaces()[space].owner != no_space;
    }
    std::size_t cut_parent(std::size_t space) const noexcept { return input_.spaces()[space].parent; }
    std::size_t cut_owner(std::size_t space) const noexcept { return input_.spaces()[space].owner; }

    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
    bool ancestor(std::size_t ancestor_id, std::size_t child_space) const {
        const auto spaces = input_.spaces().spaces();
        if (spaces[child_space].parent_valid) {
            for (auto next = spaces[child_space].parent; next != no_space; next = spaces[next].parent)
                if (owner(next) == ancestor_id)
                    return true;
            return false;
        }
        const auto chain = get_chain(child_space, space_link::parent);
        for (const auto* record : std::span{chain}.subspan(1))
            if (owner(input_.spaces().find(record->id)) == ancestor_id)
                return true;
        return false;
    }

    std::optional<membership_part> portal(std::size_t index) {
        const auto& source = plan_.portals[index];
        const auto& record = std::get<cave_portal>(source.record->value);
        const auto lower = cold_chain_height(fp_, context_, plan_, source.lower, point_);
        const auto upper =
            source.upper ? std::optional{cold_chain_height(fp_, context_, plan_, *source.upper, point_)} : std::nullopt;
        if (y_ && (*y_ < lower || (upper && *upper <= *y_)))
            return std::nullopt;
        const auto space = space_for(input_, record.to_space);
        const auto occupied_space = target(space);
        const auto resolved_owner = y_ ? occupied_space : owner(space);
        const auto provenance = take_fact();
        auto& part = scratch_.facts[provenance].part;
        part.space = id(occupied_space);
        part.owner = id(resolved_owner);
        part.lower = lower;
        part.upper = upper;
        part.floor.owner = record.band_bottom.id;
        part.ceiling.owner = record.band_top ? record.band_top->id : "open-top";
        part.portal = true;
        return membership_part{space,    resolved_owner, lower, upper,          {},        {},
                               no_space, no_space,       {},    occupied_space, provenance};
    }

    std::optional<membership_part> candidate(std::size_t index) {
        const auto& candidate = plan_.candidates[index];
        const auto& record = std::get<space_footprint>(candidate.footprint->value);
        const auto lower = cold_bound_height(fp_, context_, candidate.bounds[0], point_);
        const auto upper = cold_bound_height(fp_, context_, candidate.bounds[1], point_);
        if (!lower || (record.upper.kind != bound_kind::open_top && !upper))
            throw missing_bound(candidate.footprint->id);
        if (prism_count() != 0 || !y_) {
            if (upper && *upper <= *lower)
                return std::nullopt;
        } else if (*y_ < *lower || (upper && *upper <= *y_)) {
            return std::nullopt;
        }
        const auto selected = target(candidate.space), occupied_space = target(selected),
                   resolved_owner = owner(candidate.space);
        const auto provenance = take_fact();
        auto& fact = scratch_.facts[provenance];
        auto& part = fact.part;
        part.space = id(occupied_space);
        part.owner = id(resolved_owner);
        part.lower = *lower;
        part.upper = upper;
        part.floor.owner = canonical_boundary_id(record.lower);
        part.ceiling.owner = canonical_boundary_id(record.upper);
        fact.faces = candidate.bounds;
        if (prism_count() != 0)
            identify(part);
        const auto tag = prism_count() != 0 ? std::nullopt : candidate.bounds[0].legacy;
        return membership_part{selected, resolved_owner, *lower, upper,          {},        {},
                               no_space, no_space,       tag,    occupied_space, provenance};
    }

    std::size_t prism_owner(std::size_t index) const { return owner(space_for(input_, prism(index).space)); }
    std::size_t prism_parent(std::size_t index) const { return owner(space_for(input_, prism(index).parent)); }

    space_refusal prism_stop(const stopped_prism& stopped, membership_status status) const {
        const bool deep = status == capacity_exceeded;
        space_refusal reason{deep ? refusal_reason::work_capacity_exceeded : refusal_reason::space_prism_parent_cycle};
        reason.detail.record_id(input_.prisms()[stopped.prism]->id);
        reason.space_id = prism(stopped.prism).space.id;
        if (deep)
            reason.detail.budget("MaxRecordDepth")
                .actual_count(static_cast<std::int64_t>(stopped.depth))
                .limit(input_.source().scope.limits.record_depth);
        else
            reason.related_record_id = prism(stopped.prism).parent.id;
        return reason;
    }

    membership_status validate_prism(std::size_t index) const {
        const auto& record = prism(index);
        const auto& view = input_.indexed();
        const auto& row = *input_.prisms()[index];
        const auto storey = record.storey_id && view.has_effective_context
                                ? std::ranges::find(view.building.storeys, *record.storey_id, &space_storey::id)
                                : view.building.storeys.end();
        // A prism with a null instance id fits no storey, as in C#.
        if (storey == view.building.storeys.end() || storey->version != 1 || !record.instance_id ||
            storey->instance.value_or("") != *record.instance_id) {
            const auto reason = storey == view.building.storeys.end() ? refusal_reason::reference_missing
                                : storey->version != 1 ? refusal_reason::schema_payload_version_unsupported
                                                       : refusal_reason::authored_ownership_mismatch;
            space_refusal failure{reason};
            failure.detail.record_id(row.id).subject_kind("storey").field_path(
                storey == view.building.storeys.end() ? "StoreyId"
                : storey->version != 1                ? "Storey.PayloadVersion"
                                                      : "Storey.InstanceId");
            failure.space_id = record.space.id;
            if (record.storey_id)
                failure.detail.entity_id(*record.storey_id);
            if (storey != view.building.storeys.end()) {
                if (record.instance_id)
                    failure.detail.instance_id(*record.instance_id);
                failure.detail.resolution_status(invalid_resolution);
                if (storey->version != 1)
                    failure.detail.actual_version(storey->version).supported_versions({1});
                else if (storey->instance)
                    failure.detail.actual_text(*storey->instance);
            }
            throw membership_cold_failure{project_membership_refusal(failure), failure};
        }
        const auto space_index = space_for(input_, record.space);
        static_cast<void>(prism_parent(index));
        const auto& space = std::get<space_record>(input_.spaces()[space_index].record->value);
        if (space.kind != space_kind::room || !space.parent || compare_record_ref(*space.parent, record.parent) != 0) {
            space_refusal failure{refusal_reason::space_prism_parent_mismatch};
            failure.detail.record_id(row.id);
            failure.space_id = record.space.id;
            failure.related_record_id = record.parent.id;
            throw membership_cold_failure{missing_geometry, failure};
        }
        return resolved;
    }

    bool prism_contains(std::size_t index) {
        const auto& record = prism(index);
        const auto id = input_.prisms()[index]->id;
        const bool low_finite = std::isfinite(record.lower_y),
                   both_finite = low_finite && std::isfinite(record.upper_y);
        if (!both_finite || record.lower_y >= record.upper_y) {
            space_refusal failure{both_finite ? refusal_reason::space_prism_separation_invalid
                                              : refusal_reason::value_nonfinite};
            failure.detail.record_id(id)
                .resolution_status(invalid_resolution)
                .field_path(low_finite ? "UpperY" : "LowerY")
                .actual_number(static_cast<double>(low_finite ? record.upper_y : record.lower_y));
            if (both_finite)
                failure.detail.minimum_number(static_cast<double>(record.lower_y))
                    .maximum_number(static_cast<double>(record.upper_y));
            failure.space_id = record.space.id;
            throw membership_cold_failure{invalid, failure};
        }
        const auto& rings = input_.prism_rings(fp_, *input_.prisms()[index]);
        if (const auto* error = std::get_if<membership_prepare_failure>(&rings))
            throw prism_failure(*error);
        return std::ranges::any_of(std::get<std::vector<membership_ring_storage>>(rings),
                                   [&](const auto& ring) { return ring.polygon.contains(fp_, point_); });
    }

    std::pair<exact_value, exact_value> prism_heights(std::size_t index) const {
        const auto& source = prism(index);
        const auto id = input_.prisms()[index]->id;
        if (!std::isfinite(source.lower_y) || !std::isfinite(source.upper_y) || source.lower_y >= source.upper_y)
            throw membership_cold_failure{invalid, {}};
        const auto heights = cold_geometry(placed_prism_heights(fp_, source, input_.prism_pose(id)));
        if (const auto* failure = std::get_if<membership_cold_failure>(&heights)) {
            auto reason = failure->reason();
            if (reason && reason->detail.reason == refusal_reason::space_prism_separation_invalid) {
                reason->detail.record_id(id);
                reason->space_id = source.space.id;
            }
            throw membership_cold_failure{failure->status(), std::move(reason)};
        }
        return std::get<prism_height_pair>(heights);
    }

    membership_part child(std::size_t index, std::size_t parent_index, const membership_part& root, exact_value lower,
                          exact_value upper, bool parent_low, bool parent_high) {
        const auto& authored = prism(index);
        const auto own = prism_owner(index);
        const auto provenance = take_fact();
        const auto& base = scratch_.facts[root.provenance];
        auto& fact = scratch_.facts[provenance];
        auto& part = fact.part;
        part.space = part.owner = id(own);
        part.lower = lower;
        part.upper = upper;
        part.floor =
            parent_low ? base.part.floor : cold_value(input_.boundary(input_.prisms()[index]->id, "prism-lower"));
        part.ceiling =
            parent_high ? base.part.ceiling : cold_value(input_.boundary(input_.prisms()[index]->id, "prism-upper"));
        part.authored_parent = authored.parent;
        part.path.assign(base.part.path.begin(), base.part.path.end());
        part.path.insert(part.path.end(), {authored.parent.id, base.part.floor.owner, base.part.floor.role,
                                           base.part.ceiling.owner, base.part.ceiling.role});
        if (parent_low)
            fact.faces[0] = base.faces[0];
        if (parent_high)
            fact.faces[1] = base.faces[1];
        return {own, own, lower, upper, {}, {}, parent_index, index, {}, own, provenance};
    }

    int direction(const membership_part& part, bool upper) const {
        return cold_bound_direction(fp_, context_, scratch_.facts[part.provenance].faces[upper ? 1 : 0], point_);
    }

    membership_part carve(membership_part part, exact_value lower, std::optional<exact_value> upper,
                          const membership_part* lower_cut, const membership_part* upper_cut) {
        const auto provenance = take_fact();
        auto& fact = scratch_.facts[provenance];
        fact = scratch_.facts[part.provenance];
        fact.part.lower = lower;
        fact.part.upper = upper;
        if (lower_cut)
            fact.part.floor = scratch_.facts[lower_cut->provenance].part.ceiling;
        if (upper_cut)
            fact.part.ceiling = scratch_.facts[upper_cut->provenance].part.floor;
        part.lower = lower;
        part.upper = upper;
        part.provenance = provenance;
        return part;
    }

    void materialize(const membership_part& item, bool identifying, membership_occupied_part& into) const {
        into = scratch_.facts[item.provenance].part;
        if (identifying && (!into.portal || y_))
            identify(into);
    }

    /// The records from a space along its links. The next walk of the same kind overwrites them.
    std::span<const topology_record* const> get_chain(std::size_t space, space_link way) const {
        auto& walk = way == space_link::alias ? scratch_.aliases : scratch_.lineage;
        const auto walked =
            space_chain(input_.indexed(), *input_.spaces()[space].record, way, input_.spaces().spaces().size(), walk);
        if (const auto* refusal = std::get_if<space_refusal>(&walked))
            throw membership_cold_failure{project_membership_refusal(*refusal), *refusal};
        return std::get<std::span<const topology_record* const>>(walked);
    }

  private:
    const prism_domain& prism(std::size_t index) const { return std::get<prism_domain>(input_.prisms()[index]->value); }
    std::string_view id(std::size_t s) const { return input_.spaces()[s].record->id; }

    std::size_t take_fact() {
        if (used_ == scratch_.facts.size())
            scratch_.facts.emplace_back();
        auto& fact = scratch_.facts[used_];
        auto& part = fact.part;
        part.space = {};
        part.owner = {};
        part.lower = {};
        part.upper.reset();
        part.floor = {};
        part.ceiling = {};
        part.path.clear();
        part.authored_parent.reset();
        part.portal = false;
        fact.faces = {};
        return used_++;
    }

    void identify(membership_occupied_part& part) const {
        if (part.floor.role.empty())
            part.floor = cold_value(input_.boundary(part.floor.owner, "canonical-floor"));
        if (part.ceiling.role.empty())
            part.ceiling =
                cold_value(input_.boundary(part.ceiling.owner, part.upper ? "canonical-ceiling" : "open-top"));
    }

    static membership_cold_failure prism_failure(const membership_prepare_failure& failure) {
        if (const auto& reason = failure.reason())
            return {project_membership_refusal(*reason), reason};
        switch (failure.status()) {
        case membership_prepare_status::not_representable:
            return precision;
        case membership_prepare_status::capacity_exceeded:
            return capacity;
        default:
            return missing;
        }
    }

    const fp::FpScope& fp_;
    const membership_cold_view& input_;
    const membership_cold_plan& plan_;
    const membership_bound_context& context_;
    exact_xz point_;
    std::optional<exact_value> y_;
    membership_cold_scratch& scratch_;
    std::size_t used_ = 0;
};

/// Drops every key that came before and keeps the order of the others.
void keep_first_keys(std::vector<std::string_view>& keys, arrival_groups& groups) {
    groups.build(keys.size(), [&](std::size_t a, std::size_t b) { return keys[a].compare(keys[b]); });
    std::size_t kept = 0;
    for (std::size_t i = 0; i < keys.size(); ++i)
        if (groups.fresh(i))
            keys[kept++] = keys[i];
    keys.resize(kept);
}

/// Adds the keys of one indoor surface when its span holds the point.
void add_indoor(const fp::FpScope& fp, const membership_cold_view& input, const membership_bound_context& context,
                const effective_surface& surface, exact_point world, std::vector<std::string_view>& keys) {
    const auto& view = input.indexed();
    const auto& indoor = filled(surface.indoor);
    static_cast<void>(cold_value(cold_record(view, indoor.parent_space, "MapSpaceDoc")));
    const auto xz = horizontal(world);
    const auto candidates = cold_value(cold_geometry(cells_at(fp, surface, xz)));
    for (const auto cell : candidates.data()) {
        const auto key = patch_for_cell(surface.ground.id, cell);
        const auto acquired = view.patch(key);
        if (acquired.status != surface_patch_status::present && acquired.status != surface_patch_status::known_empty) {
            space_refusal reason{refusal_reason::patch_unavailable};
            reason.detail.patch(key)
                .surface_id(surface.ground.id)
                .slot_cell(slot_cell(cell.x, cell.z))
                .record_id(indoor.id);
            reason.patch_status = acquired.status;
            throw membership_cold_failure{missing_geometry, reason};
        }
        if (acquired.payload == nullptr)
            continue;
        const auto& patch = acquired.payload->data();
        const auto slot = slot_cell(cell.x, cell.z);
        const auto local = patch_coordinates(patch, slot);
        if (!patch_has_cell(patch, local) ||
            (patch
                 .cells[static_cast<std::size_t>(local.z) * static_cast<std::size_t>(patch.rectangle.width) +
                        static_cast<std::size_t>(local.x)]
                 .flags &
             2U) == 0)
            continue;
        const auto read = static_cast<std::size_t>(view.read(key) - view.reads.data());
        const auto span = [&](std::int32_t offset) {
            const auto height = cold_span_height(fp, context, {read, slot}, xz, offset);
            if (!height)
                throw missing_bound(indoor.id);
            return *height;
        };
        const auto lower = span(indoor.lower_offset_units);
        const auto upper = span(indoor.upper_offset_units);
        if (world.y >= lower && world.y < upper) {
            keys.push_back(indoor.id);
            for (const auto tag : indoor.domain_tags)
                keys.push_back(tag);
        }
    }
}

void resolve(const fp::FpScope& fp, const membership_cold_view& input, const membership_bound_context& context,
             const cold_kernel_input& adapter, std::size_t selected, exact_point world,
             membership_cold_scratch& scratch, membership_cold_observation& into) {
    const auto space = adapter.target(selected);
    into.parents.clear();
    into.domain_keys.clear();
    const auto chain = adapter.get_chain(space, space_link::parent);
    into.settle(resolved);
    into.space = chain.front()->id;
    for (std::size_t i = 0; i < chain.size(); ++i) {
        if (i != 0)
            into.parents.push_back(chain[i]->id);
        into.domain_keys.push_back(chain[i]->id);
    }
    auto& ancestors = scratch.ancestors;
    ancestors.assign(into.domain_keys.begin(), into.domain_keys.end());
    std::ranges::sort(ancestors);
    for (const auto* ancestor : chain)
        for (const auto tag : std::get<space_record>(ancestor->value).domain_tags)
            into.domain_keys.push_back(tag);

    for (const auto* surface : input.indoor_surfaces())
        if (std::ranges::binary_search(ancestors, filled(surface->indoor).parent_space.id))
            add_indoor(fp, input, context, *surface, world, into.domain_keys);
    keep_first_keys(into.domain_keys, scratch.keys);
}

/// Meets the refusals of the targets of a column in their order. A lineage and an indoor surface that an earlier target
/// has met refuse none of the later ones.
void check_targets(const fp::FpScope& fp, const membership_cold_view& input, const membership_bound_context& context,
                   const cold_kernel_input& adapter, exact_point world, membership_cold_scratch& scratch) {
    auto& groups = scratch.target_groups;
    const auto& targets = scratch.targets;
    groups.build(targets.size(), [&](std::size_t a, std::size_t b) { return targets[a] <=> targets[b]; });
    scratch.work.begin_walk();
    scratch.span_reads = 0;
    const auto spaces = input.spaces().spaces();
    for (std::size_t i = 0; i < targets.size(); ++i) {
        if (!groups.fresh(i))
            continue;
        const auto space = adapter.target(targets[i]);
        if (!spaces[space].parent_valid) {
            resolve(fp, input, context, adapter, targets[i], world, scratch, scratch.discarded);
            continue;
        }
        auto& spans = scratch.spans;
        spans.clear();
        for (auto next = space; next != no_space && scratch.work.meet_parent(next); next = spaces[next].parent)
            std::ranges::copy(input.indoor_ranks(next), std::back_inserter(spans));
        std::ranges::sort(spans);
        for (const auto rank : spans) {
            ++scratch.span_reads;
            scratch.discarded.domain_keys.clear();
            add_indoor(fp, input, context, *input.indoor_surfaces()[rank], world, scratch.discarded.domain_keys);
        }
    }
}

void collect_column(const fp::FpScope& fp, const membership_cold_view& view, const membership_bound_context& context,
                    cold_kernel_input& adapter, membership_cold_scratch& scratch, exact_point world,
                    membership_cold_result& out) {
    auto& targets = scratch.targets;
    targets.clear();
    const auto append = [&](const membership_part& part) {
        check_membership_part(targets.size());
        auto& facts = out.column.append();
        adapter.materialize(part, adapter.prism_count() != 0, facts);
        targets.push_back(adapter.prism_count() != 0 && !facts.portal ? part.occupied : part.space);
    };
    for (std::size_t i = 0; i < adapter.portal_count(); ++i)
        if (const auto band = adapter.portal(i))
            append(*band);
    membership_point_kernel kernel(adapter, scratch.work);
    if (const auto status = kernel.column(); status != resolved) {
        const auto& stopped = kernel.stopped();
        throw membership_cold_failure{status,
                                      stopped ? std::optional{adapter.prism_stop(*stopped, status)} : std::nullopt};
    }
    const auto raw = kernel.raw_parts();
    auto& cuts = scratch.cuts;
    for (const auto& item : raw) {
        // Only rooms carve: without a prism every part of the column stands as it is.
        if (adapter.prism_count() == 0) {
            append(item);
            continue;
        }
        cuts.clear();
        for (const auto& cut : raw)
            if (item.owner != cut.owner && adapter.ancestor(item.occupied, cut.occupied))
                cuts.push_back(&cut);
        // Equal cuts keep their order in the column.
        std::ranges::sort(cuts, [](const membership_part* a, const membership_part* b) {
            if (a->lower != b->lower)
                return a->lower < b->lower;
            return a->occupied != b->occupied ? a->occupied < b->occupied : std::less{}(a, b);
        });
        const membership_part* previous = nullptr;
        exact_value cursor = item.lower;
        bool unbounded_cut = false;
        const auto upper = item.upper;
        for (const auto* cut : cuts) {
            if (cut->upper && *cut->upper <= cursor)
                continue;
            if (upper && cut->lower >= *upper)
                break;
            if (cursor < cut->lower)
                append(adapter.carve(item, cursor, cut->lower, previous, cut));
            if (!cut->upper) {
                unbounded_cut = true;
                break;
            }
            cursor = *cut->upper;
            previous = cut;
        }
        if (!unbounded_cut && (!upper || cursor < *upper))
            append(adapter.carve(item, cursor, item.upper, previous, nullptr));
    }
    if (view.source().status == space_acquire_status::incomplete)
        throw membership_cold_failure{missing_geometry, incomplete_acquisition(view.source())};
    check_targets(fp, view, context, adapter, world, scratch);
    out.observation.settle(out.column.empty() ? outside : resolved);
}

bool in_scope(const fp::FpScope&, const space_scope& scope, membership_frame_point presentation,
              std::optional<exact_point> point, bool column) {
    if (point) {
        const auto admitted = exact_admission(scope, *point);
        if (const auto* inside = std::get_if<bool>(&admitted))
            return *inside;
        throw precision;
    }
    return presentation.x >= scope.minimum.x && presentation.x <= scope.maximum.x &&
           presentation.z >= scope.minimum.z && presentation.z <= scope.maximum.z &&
           (column ||
            ((!scope.min_y || presentation.y >= *scope.min_y) && (!scope.max_y || presentation.y <= *scope.max_y)));
}

} // namespace

void query_cold_membership(const membership_cold_view& input, membership_frame_point presentation,
                           std::optional<exact_point> exact, std::span<const membership_bound_request> extra,
                           const membership_bound_context* shared, bool column, bool point_budget,
                           membership_cold_scratch& scratch, membership_cold_result& into) {
    const auto& view = input.source();
    const fp::FpScope fp;
    if (exact)
        presentation = cold_presentation(fp, view.scope, *exact);
    if (presentation.frame != view.scope.frame || !finite(presentation))
        throw std::invalid_argument("cold membership point must be finite in its acquired frame");
    if (shared != nullptr && &shared->view() != &view)
        throw std::invalid_argument("bound context has a different view");
    if (!into.prepared || shared != &*into.prepared)
        into.prepared.reset();
    into.context_available = false;
    into.column.clear();
    // Fields are reset in place: the arrays of the last answer keep their room.
    auto& out = into.observation;
    out.settle(outside);
    out.presentation = presentation;
    out.witness = view.witness;
    out.point = {};
    out.space.reset();
    out.parents.clear();
    out.domain_keys.clear();
    out.legacy.reset();
    out.overlap_owners.clear();
    const auto unselected = [&] {
        into.column.clear();
        out.space.reset();
        out.parents.clear();
        out.domain_keys.clear();
        out.overlap_owners.clear();
        out.legacy.reset();
        into.clear_selection();
    };
    if (exact)
        out.point = *exact;
    else
        static_cast<void>(observer_world(presentation, out.point));
    try {
        auto query_point = out.point;
        if (!exact) {
            auto local = presentation;
            if (column)
                local.y = 0;
            if (observer_world(local, query_point) != exact_status::ok)
                throw precision;
        }
        if (!in_scope(fp, view.scope, presentation, exact, column) ||
            (column && (view.scope.min_y || view.scope.max_y)))
            throw missing;
        if (view.status == space_acquire_status::capacity_exceeded)
            throw capacity;
        if (view.status == space_acquire_status::not_representable)
            throw precision;
        const auto incomplete = view.status == space_acquire_status::incomplete;
        if (view.has_effective_context && incomplete)
            throw membership_cold_failure{missing_geometry, incomplete_acquisition(view)};
        if (input.room_failure() != membership_room_failure::none)
            throw missing;
        const auto& budgets = view.scope.limits;
        if (const auto refusal = membership_prism_refusal(
                {.records = input.prisms().size(), .corners = input.prism_vertices()}, budgets))
            throw membership_work_stopped{*refusal};
        if (!input.prisms().empty() && incomplete)
            throw membership_cold_failure{missing_geometry, incomplete_acquisition(view)};
        auto& plan = scratch.plan;
        if (const auto failure = plan_cold_membership(fp, input, horizontal(query_point), extra, shared, plan))
            throw *failure;
        const auto remaining = static_cast<std::size_t>(budgets.inspected_faces) - input.prism_vertices();
        if (shared == nullptr) {
            if (plan.pending)
                throw *plan.pending;
            into.prepared.emplace(cold_value(membership_bound_context::prepare(
                view, plan.demands, {point_context_patches(budgets), remaining}, std::move(plan.validated))));
        } else if (point_budget) {
            if (const auto failure = count_membership_point_faces(*shared, plan.demands, remaining, scratch.tally))
                throw *failure;
        }
        const auto& context = shared == nullptr ? filled(into.prepared) : *shared;
        into.context_available = true;
        scratch.work.reserve(std::clamp(plan.candidates.size() + input.prisms().size(), std::size_t{1},
                                        max_membership_parts),
                             input.prisms().size(),
                             column || view.has_effective_context || !input.prisms().empty()
                                 ? input.spaces().spaces().size()
                                 : 0);
        cold_kernel_input adapter(fp, input, plan, context, horizontal(query_point),
                                  column ? std::nullopt : std::optional{query_point.y}, scratch);
        if (column) {
            into.clear_selection();
            if (exact)
                query_point.y = {};
            collect_column(fp, input, context, adapter, scratch, query_point, into);
            return;
        }
        membership_point_kernel kernel(adapter, scratch.work);
        const auto selected = kernel.query(query_point.y);
        if (!selected.part) {
            if (const auto& stopped = kernel.stopped(); stopped) {
                out.settle(selected.status, adapter.prism_stop(*stopped, selected.status));
            } else if (selected.status == ambiguous) {
                kernel.for_each_surviving([&](const membership_part& part) {
                    out.overlap_owners.push_back(input.spaces()[part.owner].record->id);
                });
                std::ranges::sort(out.overlap_owners, ordinal_less{});
                out.settle(ambiguous, space_refusal{refusal_reason::space_occupied_overlap});
            } else if (selected.status == outside && incomplete) {
                out.settle(missing_geometry, incomplete_acquisition(view));
            } else {
                out.settle(selected.status);
            }
            into.clear_selection();
            return;
        }
        resolve(fp, input, context, adapter, selected.part->space, query_point, scratch, out);
        adapter.materialize(*selected.part, true, into.select_part());
        out.legacy = selected.part->compatibility;
    } catch (const membership_work_stopped& failure) {
        unselected();
        out.settle(capacity_exceeded, failure.count.finding());
    } catch (const membership_cold_failure& failure) {
        unselected();
        out.settle(failure.status(), failure.reason());
    } catch (const std::bad_alloc&) {
        unselected();
        out.settle(capacity_exceeded, space_refusal{refusal_reason::out_of_memory});
    }
}

membership_cold_result query_cold_membership(const membership_cold_view& input, membership_frame_point presentation,
                                             std::optional<exact_point> exact,
                                             std::span<const membership_bound_request> extra,
                                             const membership_bound_context* shared, bool column, bool point_budget) {
    membership_cold_scratch scratch;
    membership_cold_result result;
    query_cold_membership(input, presentation, exact, extra, shared, column, point_budget, scratch, result);
    return result;
}

} // namespace khaoz::worlddata::map
