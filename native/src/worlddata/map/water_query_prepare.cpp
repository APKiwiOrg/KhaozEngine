#include "water_query_prepare.hpp"

#include "paint_clip.hpp"
#include "refusal_error.hpp"
#include "water_hash.hpp"

#include <algorithm>
#include <map>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using status = water_sample_status;
using reason = refusal_reason;

status body_failure(water_body_status state) noexcept {
    switch (state) {
    case water_body_status::complete:
        return status::dry;
    case water_body_status::incomplete:
        return status::missing_geometry;
    case water_body_status::capacity_exceeded:
        return status::capacity_exceeded;
    case water_body_status::not_representable:
        return status::not_representable;
    case water_body_status::invalid:
        return status::invalid;
    }
    return status::invalid;
}

status domain_failure(const refusal& cause) noexcept {
    if (cause.reason == reason::out_of_memory)
        return status::capacity_exceeded;
    if (cause.reason == reason::work_capacity_exceeded && cause.budget().view() == "WaterDomainPairChecks")
        return status::capacity_exceeded;
    if (cause.reason == reason::geometry_not_representable)
        return status::not_representable;
    return status::invalid;
}

refusal at_body(refusal failure, const water_body& body) {
    if (!failure.has(refusal_field::entity_id))
        failure.entity_id(body.id);
    return failure;
}

bool scene_limit(const refusal& failure) noexcept {
    if (failure.reason == reason::out_of_memory)
        return true;
    const auto name = failure.budget().view();
    return failure.reason == reason::work_capacity_exceeded &&
           (name == "MaxPreparedBytes" || name == "MaxPreparedFaces" || name == "MaxSelectedResources" ||
            name == "MaxPatchScopes");
}

void remember_failure(water_query_entry& entry, const refusal& cause, std::string detail) {
    entry.failure = domain_failure(cause);
    entry.finding.emplace(cause.reason).detail = at_body(cause, *entry.authored);
    entry.detail = std::move(detail);
}

void keep_query_geometry(water_query_entry& result, water_body_geometry&& body,
                         scene_acquisition_admission::workspace& work) {
    if (const auto& finding = body.finding; finding) {
        if (scene_limit(finding->detail))
            reject(finding->detail);
        result.finding = finding;
        if (auto& failure = result.finding; failure)
            failure->detail = at_body(failure->detail, *result.authored);
    }
    result.failure = body_failure(body.status);
    result.detail = std::move(body.detail);
    if (body.domain)
        result.domain.reset();
    result.keep_fragments(body, work);
    work.reserve(sizeof(water_query_entry::compiled));
    result.effective =
        std::make_unique<water_query_entry::compiled>(body.status, std::move(body.digest), std::move(body.domain));
}

water_query_entry prepare_body(const fp::FpScope& fp, const map_effective_view& view, const water_body& published,
                               water_body_input source, scene_acquisition_admission::workspace& work) {
    water_query_entry result{};
    result.authored = &published;
    result.nominal = published.surface_y;
    if (exact_value::from_single(published.surface_y, result.level) != exact_status::ok) {
        remember_failure(
            result,
            refusal(reason::geometry_not_representable).field_path("SurfaceY").actual_number(published.surface_y),
            "surface not representable");
        return result;
    }
    try {
        auto level = result.level;
        if (source.pose) {
            exact_value local;
            if (exact_value::from_single(source.authored.surface_y, local) != exact_status::ok)
                throw paint::precision_error{};
            level = paint::take(source.pose->height(fp, local));
        }
        water_pair_budget pairs;
        auto shape =
            compile_water_domain(fp, source.authored.domain, source.pose, pairs, *std::pmr::new_delete_resource());
        if (const auto* error = std::get_if<water_domain_failure>(&shape)) {
            const auto& first = error->findings.front();
            remember_failure(result, first, water_domain_issue_text(first));
            return result;
        }
        result.domain.emplace(std::get<water_domain_shape>(std::move(shape)));
        if (auto& domain = result.domain; domain && water_uses_occupied(fp, view, source, *domain)) {
            work.reserve(sizeof(water_query_limbs));
            result.limbs = std::make_unique<water_query_limbs>(work);
            water_query_limbs transient_limbs(work);
            source.limbs = &transient_limbs;
            source.scene = &work;
            auto compiled = compile_water_body(fp, view, source, {}, std::nullopt, &published);
            if (const auto* error = std::get_if<refusal>(&compiled))
                reject(*error);
            keep_query_geometry(result, std::get<water_body_geometry>(std::move(compiled)), work);
            result.level = level;
            result.nominal = level.to_single();
        }
    } catch (const water_work_refusal& error) {
        result.domain.reset();
        remember_failure(result, error.finding, water_domain_issue_text(error.finding));
    } catch (const refusal_error& error) {
        if (scene_limit(error.detail))
            reject(at_body(error.detail, published));
        result.domain.reset();
        remember_failure(result, error.detail, water_domain_issue_text(error.detail));
    } catch (const paint::precision_error&) {
        result.domain.reset();
        remember_failure(result, refusal(reason::geometry_not_representable).field_path("Domain"),
                         "domain not representable");
    }
    if (!result.effective)
        result.limbs.reset();
    return result;
}

std::string query_digest(const fp::FpScope& fp, const water_query_input& input,
                         std::span<const water_query_entry> bodies) {
    const auto root = water_block::retain_views(input.media, input.bodies);
    auto snapshot = hash_water(fp, "kemap/water-set/1", [&](auto& out) { root->write(out); });
    if (!std::ranges::any_of(bodies, [](const auto& body) { return static_cast<bool>(body.effective); }))
        return snapshot;
    std::vector<const water_query_entry*> sorted;
    sorted.reserve(bodies.size());
    for (const auto& body : bodies)
        sorted.push_back(&body);
    std::ranges::sort(sorted, ordinal_less{}, [](const auto* body) { return body->authored->id; });
    return hash_water(fp, "kemap/effective-water-query/1", [&](auto& out) {
        out.array([&] {
            out.text(snapshot);
            for (const auto* body : sorted) {
                out.text(body->authored->id);
                out.text(body->effective ? body->effective->digest : water_body_manifest(fp, *body->authored));
            }
        });
    });
}

water_query make_query(const fp::FpScope& fp, const membership_cold_view& view, const water_query_input& input,
                       scene_acquisition_admission& admission) {
    auto preparation = admission.begin();
    auto ranks = admission.begin();
    std::map<std::string_view, const water_body*, ordinal_less> local;
    std::map<std::string_view, const effective_transform*, ordinal_less> poses;
    const auto add = [&](auto& index, std::string_view id, const auto* value) {
        const auto position = index.lower_bound(id);
        if (position == index.end() || position->first != id) {
            ranks.reserve(64);
            index.emplace_hint(position, id, value);
        }
    };
    for (const auto* body : input.local)
        add(local, body->id, body);
    for (const auto& row : input.transforms)
        if (row.kind == "WaterBody")
            add(poses, row.owner_id, &row.pose);

    std::vector<water_query_entry> entries;
    entries.reserve(input.bodies.size());
    for (const auto& published : input.bodies) {
        auto body_work = admission.begin();
        const auto local_row = local.find(published.id);
        const auto frame = poses.find(published.id);
        std::optional<resource_pose> pose;
        if (frame != poses.end())
            pose.emplace(*frame->second);
        try {
            auto entry = prepare_body(
                fp, view.source(), published,
                {local_row == local.end() ? published : *local_row->second, input.media, pose ? &*pose : nullptr},
                body_work);
            const auto retained = entry.compiled_inventory();
            body_work.keep(retained);
            body_work.transfer_to(preparation, retained);
            if (entry.limbs)
                entry.limbs->detach();
            entries.push_back(std::move(entry));
        } catch (const refusal_error& error) {
            reject(at_body(error.detail, published));
        }
    }
    ranks.reserve(512U + 8U * entries.size());
    auto digest = query_digest(fp, input, entries);
    return water_query(view, std::move(entries), std::move(digest), preparation);
}

} // namespace

water_query_result prepare_water_query(const fp::FpScope& fp, const membership_cold_view& view,
                                       const water_query_input& input) try {
    if (input.admission)
        return make_query(fp, view, input, *input.admission);
    scene_acquisition_admission admission(input.scene_limits ? *input.scene_limits : scene_acquisition_limits{});
    return make_query(fp, view, input, admission);
} catch (const refusal_error& error) {
    return error.detail;
} catch (const std::bad_alloc&) {
    return refusal(reason::out_of_memory);
}

} // namespace khaoz::worlddata::map
