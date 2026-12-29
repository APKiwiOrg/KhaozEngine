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

water_query_entry prepare_body(const fp::FpScope& fp, const map_effective_view& view, const water_body& published,
                               const water_body_input& source) {
    water_query_entry result{&published, {}, published.surface_y, {}, {}, status::dry, {}, {}, {}};
    if (exact_value::from_single(published.surface_y, result.level) != exact_status::ok) {
        result.failure = status::not_representable;
        result.detail = "surface not representable";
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
            result.failure = domain_failure(error->findings.front());
            result.detail = water_domain_issue_text(error->findings.front());
            return result;
        }
        result.domain.emplace(std::get<water_domain_shape>(std::move(shape)));
        if (water_uses_occupied(fp, view, source, *result.domain)) {
            auto compiled = compile_water_body(fp, view, source, {}, std::nullopt, &published);
            if (const auto* error = std::get_if<refusal>(&compiled))
                reject(*error);
            auto& body = std::get<water_body_geometry>(compiled);
            result.failure = body_failure(body.status);
            result.detail = body.detail;
            result.effective.emplace(std::move(body));
            result.level = level;
            result.nominal = level.to_single();
        }
    } catch (const water_work_refusal& error) {
        result.domain.reset();
        result.failure = domain_failure(error.finding);
        result.detail = water_domain_issue_text(error.finding);
    } catch (const refusal_error& error) {
        if (error.detail.reason == reason::out_of_memory)
            throw std::bad_alloc{};
        result.domain.reset();
        result.failure = domain_failure(error.detail);
        result.detail = water_domain_issue_text(error.detail);
    } catch (const paint::precision_error&) {
        result.domain.reset();
        result.failure = status::not_representable;
        result.detail = "domain not representable";
    }
    return result;
}

std::string query_digest(const fp::FpScope& fp, const water_query_input& input,
                         std::span<const water_query_entry> bodies) {
    const auto root = water_block::retain_views(input.media, input.bodies);
    auto snapshot = hash_water(fp, "kemap/water-set/1", [&](auto& out) { root->write(out); });
    if (!std::ranges::any_of(bodies, [](const auto& body) { return body.effective.has_value(); }))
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

} // namespace

water_query prepare_water_query(const fp::FpScope& fp, const membership_cold_view& view,
                                const water_query_input& input) {
    std::map<std::string_view, const water_body*, ordinal_less> local;
    std::map<std::string_view, const effective_transform*, ordinal_less> poses;
    for (const auto* body : input.local)
        local.try_emplace(body->id, body);
    for (const auto& row : input.transforms)
        if (row.kind == "WaterBody")
            poses.try_emplace(row.owner_id, &row.pose);
    std::vector<water_query_entry> entries;
    entries.reserve(input.bodies.size());
    for (const auto& published : input.bodies) {
        const auto local_row = local.find(published.id);
        const auto frame = poses.find(published.id);
        std::optional<resource_pose> pose;
        if (frame != poses.end())
            pose.emplace(*frame->second);
        entries.push_back(prepare_body(
            fp, view.source(), published,
            {local_row == local.end() ? published : *local_row->second, input.media, pose ? &*pose : nullptr}));
    }
    auto digest = query_digest(fp, input, entries);
    return water_query(view, std::move(entries), std::move(digest));
}

} // namespace khaoz::worlddata::map
