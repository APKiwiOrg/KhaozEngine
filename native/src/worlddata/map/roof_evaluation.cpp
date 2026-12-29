#include "roof_evaluation.hpp"

#include "membership_byte_sizes.hpp"

#include "common/fp_scope.hpp"
#include "filled.hpp"
#include "map_text.hpp"
#include "membership_cold_query.hpp"
#include "prism_coverage.hpp"
#include "refusal_error.hpp"
#include "roof_intent_index.hpp"
#include "scene_acquisition_admission.hpp"
#include "scoped_scene.hpp"

#include <algorithm>
#include <limits>
#include <new>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {

static_assert(sizeof(std::optional<validated_ground>) <= membership_byte_sizes::patch_descriptor);

struct roof_evaluation_state {
    membership_prepared_view geometry;
    roof_intent intent;
};

static_assert(!membership_byte_sizes::release_container_layout ||
              sizeof(roof_evaluation_state) <= membership_byte_sizes::roof_state);

std::optional<membership_prepare_failure> membership_face_allowance::reserve(std::uint64_t asked) {
    if (shared_) {
        try {
            auto workspace = shared_->begin();
            workspace.reserve_compilation(asked, 0);
            return std::nullopt;
        } catch (const refusal_error&) {
            return membership_prepare_failure{
                membership_prepare_status::capacity_exceeded,
                {},
                membership_face_capacity{asked, shared_->counts().prepared_faces, limit_}};
        }
    }
    if (asked > limit_ - used_)
        return membership_prepare_failure{
            membership_prepare_status::capacity_exceeded, {}, membership_face_capacity{asked, used_, limit_}};
    used_ += asked;
    return std::nullopt;
}

namespace {

using enum roof_prepare_status;

class header_charge {
  public:
    bool add(std::uint64_t units, std::uint64_t stride) noexcept {
        if (units > (maximum - bytes) / stride)
            return false;
        bytes += units * stride;
        return true;
    }

    static constexpr auto maximum = static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max());
    std::uint64_t bytes = 0;
};

bool charge_intent(header_charge& charge, roof_intent_view intent, const roof_intent_index& ids) noexcept {
    if (!charge.add(intent.roofs.size(), 512) || !charge.add(intent.links.size(), 512) ||
        !charge.add(intent.groups.size(), 512))
        return false;
    for (const auto& group : intent.groups)
        if (!charge.add(group.rooms.size(), 64))
            return false;
    for (const auto& link : intent.links) {
        if (!charge.add(link.rooms.size(), 64))
            return false;
        for (const auto& attached : link.groups)
            if (!charge.add(ids.expanded_rooms(attached.id), 64))
                return false;
    }
    return true;
}

std::optional<roof_scene_header> scene_header(const roof_scene& scene, const membership_preparation& preparation,
                                              const roof_intent_index& ids, std::size_t& intent_bytes) noexcept {
    // The released scene allowance uses the managed borrowed-input header, including its 64-bit scratch layout.
    constexpr auto exact_storage = 24 * (129 + 2) * 4 + 64;
    constexpr auto part_stride = 2 * 136 + 4 + 1;
    const auto& inventory = preparation.inventory();
    const auto records = preparation.records();
    const auto count = records.size();
    header_charge charge;
    if (count > header_charge::maximum / 16 || !charge.add(1, 4096 + exact_storage + 256) ||
        !charge.add(scene.view.surfaces.size(), 512) || (count != 0 && !charge.add(count, count * 16)) ||
        !charge.add(inventory.parts, part_stride) || !charge.add(inventory.prisms, 1))
        return std::nullopt;
    for (const auto* record : records)
        if (record != nullptr && (!charge.add(1, 4096) || !charge.add(utf16_length(record->id), 16)))
            return std::nullopt;
    const auto geometry_bytes = charge.bytes;
    if (!charge_intent(charge, scene.intent, ids))
        return std::nullopt;
    intent_bytes = static_cast<std::size_t>(charge.bytes - geometry_bytes);
    const bool cells = std::ranges::any_of(inventory.patches, [](const auto& patch) { return patch.has_value(); });
    return roof_scene_header{
        charge.bytes,   0, static_cast<std::size_t>(cells), count, inventory.footprints, inventory.prisms,
        inventory.parts};
}

roof_prepare_status project(membership_prepare_status status) noexcept {
    switch (status) {
    case membership_prepare_status::complete:
        return complete_for_scope;
    case membership_prepare_status::invalid:
        return invalid;
    case membership_prepare_status::capacity_exceeded:
        return capacity_exceeded;
    case membership_prepare_status::not_representable:
        return not_representable;
    }
    return invalid;
}

membership_status project(roof_prepare_status status) noexcept {
    switch (status) {
    case capacity_exceeded:
        return membership_status::capacity_exceeded;
    case not_representable:
        return membership_status::not_representable;
    default:
        return membership_status::invalid;
    }
}

roof_prepare_result refuse(roof_prepare_status status, std::optional<roof_preparation_counts> counts = {},
                           std::optional<space_refusal> reason = {}) noexcept {
    return {{status, std::move(reason)}, {}, counts, {}};
}

roof_prepare_result refuse_capacity(const roof_preparation_counts& counts, roof_capacity detail,
                                    std::optional<space_refusal> reason = {}) noexcept {
    return {{capacity_exceeded, std::move(reason)}, {}, counts, detail};
}

roof_prepare_result face_refusal(const roof_preparation_counts& counts, membership_face_capacity faces) noexcept {
    return refuse_capacity(counts,
                           {roof_capacity_limit::prepared_faces, faces.used + faces.asked, faces.limit, faces.used});
}

roof_prepare_result byte_refusal(const roof_preparation_counts& counts, membership_byte_request request,
                                 std::uint64_t limit) noexcept {
    const auto used = limit - request.remaining;
    const auto demand = used + std::min(request.asked, std::numeric_limits<std::uint64_t>::max() - used);
    return refuse_capacity(counts, {roof_capacity_limit::prepared_bytes, demand, limit, used});
}

roof_prepare_result refuse_compilation(const roof_preparation_counts& counts, const membership_prepare_failure& failure,
                                       const membership_byte_refusal& bytes, std::uint64_t limit) noexcept {
    if (failure.faces)
        return face_refusal(counts, *failure.faces);
    if (bytes)
        return byte_refusal(counts, *bytes, limit);
    return refuse(project(failure.status()), counts, failure.reason());
}

roof_policy_result roof_policy_without_memory(const map_effective_view& view) noexcept {
    return {
        {membership_status::capacity_exceeded, space_refusal{refusal_reason::out_of_memory}}, {}, view.witness, {}, {}};
}

} // namespace

roof_evaluation_buffer::roof_evaluation_buffer(std::shared_ptr<const roof_evaluation_state> state) noexcept
    : state_(std::move(state)) {}

roof_prepare_result roof_evaluation_buffer::prepare(const roof_scene& scene, bool require_complete_policy) try {
    const fp::FpScope fp;
    if (!scene.complete_for_scope || !scene.view.witness.complete ||
        scene.view.status != space_acquire_status::complete)
        return refuse(invalid);
    namespace charge = membership_byte_sizes;
    membership_byte_refusal bytes;
    const auto byte_limit = scene.limits.prepared_bytes;
    const auto index = membership_record_index::measure(scene.view, static_cast<std::size_t>(byte_limit), &bytes);
    if (!index)
        return byte_refusal({}, filled(bytes), byte_limit);
    auto measurement_bytes = static_cast<std::size_t>(byte_limit) - index->bytes;
    if (!reserve_membership_bytes(scene.view.reads.size(), charge::patch_descriptor, measurement_bytes, &bytes) ||
        !reserve_membership_bytes(scene.view.records.size(), charge::space, measurement_bytes, &bytes))
        return byte_refusal({}, filled(bytes), byte_limit);
    const auto measured_storage = static_cast<std::size_t>(byte_limit) - measurement_bytes;
    auto measurement_workspace = measurement_bytes;
    constexpr auto walk = charge::rank + 1;
    constexpr auto prism_owners = 2 * charge::rank;
    static_assert(sizeof(membership_space) <= charge::space);
    if (!reserve_membership_bytes(scene.view.records.size(), std::max(walk, prism_owners), measurement_workspace,
                                  &bytes))
        return byte_refusal({}, filled(bytes), byte_limit);
    const membership_prepare_limits measure_limits{0, measured_storage};
    auto measured = membership_preparation::measure(scene.view, measure_limits, scene.complete_for_scope,
                                                    membership_preparation::measurement::scene_header);
    if (const auto* failure = std::get_if<membership_prepare_failure>(&measured))
        return refuse(project(failure->status()), {}, failure->reason());
    auto& preparation = std::get<membership_preparation>(measured);
    if (!roof_intent_index::reserve_bytes(scene.intent, measurement_bytes, bytes))
        return byte_refusal({}, filled(bytes), byte_limit);
    const auto intent_index_bytes = static_cast<std::size_t>(byte_limit) - measurement_bytes - measured_storage;
    const roof_intent_index ids(scene.intent);
    std::size_t intent_bytes = 0;
    const auto header = scene_header(scene, preparation, ids, intent_bytes);
    if (!header)
        return refuse(capacity_exceeded);
    roof_preparation_counts counts{};
    counts.header = *header;
    if (header->bytes > scene.limits.prepared_bytes)
        return refuse_capacity(counts,
                               {roof_capacity_limit::prepared_bytes, header->bytes, scene.limits.prepared_bytes});
    if (header->faces > scene.limits.prepared_faces)
        return refuse_capacity(counts,
                               {roof_capacity_limit::prepared_faces, header->faces, scene.limits.prepared_faces});
    if (const auto status = ids.preflight(); status != membership_prepare_status::complete)
        return refuse(project(status));
    const membership_prepare_limits workspace{0, measurement_bytes, &bytes};
    if (const auto failure = preparation.preflight_geometry(fp, workspace)) {
        if (bytes)
            return byte_refusal(counts, filled(bytes), byte_limit);
        return refuse(project(failure->status()), {}, failure->reason());
    }
    auto remaining = static_cast<std::size_t>(byte_limit - header->bytes);
    if (require_complete_policy && header->prisms != 0) {
        auto validated = validate_prism_coverage(fp, preparation, counts, remaining, bytes, scene.shared);
        if (bytes)
            return byte_refusal(counts, filled(bytes), byte_limit);
        if (validated) {
            const auto& detail = validated->detail;
            if (detail.reason == refusal_reason::work_capacity_exceeded &&
                detail.budget().view() == "MaxPreparedFaces") {
                const roof_capacity failure{roof_capacity_limit::prepared_faces,
                                            static_cast<std::uint64_t>(detail.actual_count()),
                                            static_cast<std::uint64_t>(detail.limit())};
                return refuse_capacity(counts, failure, std::move(validated));
            }
            return refuse(invalid, counts, std::move(validated));
        }
    }
    const auto covered = static_cast<std::size_t>(header->bytes) - intent_bytes;
    if (measured_storage > covered && !reserve_membership_bytes(measured_storage - covered, 1, remaining, &bytes))
        return byte_refusal(counts, filled(bytes), byte_limit);
    preparation.admit_scene_bytes(remaining, bytes);
    if (const auto failure = preparation.plan(&counts.plan))
        return refuse_compilation(counts, *failure, bytes, byte_limit);
    const auto face_limit =
        scene.shared ? static_cast<std::uint64_t>(scene.shared->limits().prepared_faces) : scene.limits.prepared_faces;
    membership_face_allowance face_allowance(face_limit, scene.shared);
    if (const auto failure = face_allowance.reserve(counts.plan.span_faces + counts.plan.chart_faces))
        return refuse_compilation(counts, *failure, bytes, byte_limit);
    const auto space_bytes = preparation.spaces().spaces().size() * sizeof(membership_space);
    const auto geometry_budget = remaining;
    auto built = std::move(preparation).finish(fp, &face_allowance, &counts, &remaining);
    if (const auto* failure = std::get_if<membership_prepare_failure>(&built))
        return refuse_compilation(counts, *failure, bytes, byte_limit);
    roof_intent intent;
    // The released header already admits the intent rows and their ID index.
    intent_bytes -= intent_index_bytes;
    const auto intent_budget = intent_bytes;
    if (!intent.build(scene.intent, ids, intent_bytes, bytes) ||
        !reserve_membership_bytes(1, membership_byte_sizes::roof_state + membership_byte_sizes::shared_control,
                                  remaining, &bytes))
        return refuse_compilation(counts, {membership_prepare_status::capacity_exceeded, {}}, bytes, byte_limit);
    if (scene.shared) {
        counts.retained_bytes =
            measured_storage + space_bytes + (geometry_budget - remaining) + (intent_budget - intent_bytes);
        counts.peak_bytes = std::max({counts.retained_bytes, counts.validation_peak_bytes,
                                      static_cast<std::size_t>(byte_limit) - std::min(remaining, measurement_bytes)});
    }
    auto state = std::make_shared<const roof_evaluation_state>(
        roof_evaluation_state{std::get<membership_prepared_view>(std::move(built)), std::move(intent)});
    return {{scene.whole_world_complete ? whole_world_complete : complete_for_scope},
            roof_evaluation_buffer(std::move(state)),
            counts,
            {}};
} catch (const std::bad_alloc&) {
    return refuse(capacity_exceeded, {}, space_refusal{refusal_reason::out_of_memory});
} catch (const std::length_error&) {
    return refuse(capacity_exceeded);
}

roof_evaluation_scratch::roof_evaluation_scratch(const roof_evaluation_buffer& buffer)
    : state_(buffer.state_), observer_(state_->geometry), rows_(state_->intent.make_rows()) {}

roof_observation roof_evaluation_buffer::evaluate(membership_frame_point point, roof_mode mode,
                                                  roof_evaluation_scratch& scratch) const {
    require_roof_mode(mode);
    if (!state_ || scratch.state_ != state_)
        throw std::invalid_argument("roof scratch has a different buffer");
    const auto observed = scratch.observer_.query(state_->geometry.source(), point);
    state_->intent.evaluate(observed, mode, scratch.rows_);
    return {observed.status, observed.space, observed.witness, scratch.rows_};
}

roof_policy_result evaluate_roof_policy(const roof_resources& resources, const roof_acquisition& acquired,
                                        membership_frame_point point, roof_mode mode) try {
    require_roof_mode(mode);
    if (!acquired.view.has_effective_context || acquired.effective_digest != resources.digest)
        throw std::invalid_argument("roof policy has a different effective view");
    const membership_cold_view view(acquired.view);
    const auto query = query_cold_membership(view, point);
    const auto& observed = query.observation;
    roof_policy_result answer{{observed.status(), observed.reason()}, observed.space, observed.witness, {}, {}};
    require_memory(answer);
    answer.rows = evaluate_cold_roof_intent(
        resources.intent, {observed.status(), observed.space, observed.point, observed.witness}, mode);
    return answer;
} catch (const std::bad_alloc&) {
    return roof_policy_without_memory(acquired.view);
}

roof_policy_result evaluate_roof_policy(const roof_scene& scene, membership_frame_point point, roof_mode mode) try {
    require_roof_mode(mode);
    const auto prepared = roof_evaluation_buffer::prepare(scene);
    if (!prepared.buffer)
        return {{project(prepared.status()), prepared.reason()}, {}, scene.view.witness, {}, prepared.status()};
    roof_evaluation_scratch scratch(*prepared.buffer);
    const auto result = prepared.buffer->evaluate(point, mode, scratch);
    return {{result.status},
            result.space,
            result.witness,
            std::vector<roof_intent_row>(result.rows.begin(), result.rows.end()),
            {}};
} catch (const std::bad_alloc&) {
    return roof_policy_without_memory(scene.view);
}

} // namespace khaoz::worlddata::map
