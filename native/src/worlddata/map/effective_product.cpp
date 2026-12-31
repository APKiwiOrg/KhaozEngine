#include "effective_product.hpp"

#include "effective_annotation_geometry.hpp"
#include "effective_product_paint.hpp"
#include "map_text.hpp"
#include "scene_preparation_inventory.hpp"
#include "verified_assets.hpp"

#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

template <typename T> T require(std::variant<T, refusal> input) {
    if (const auto* error = std::get_if<refusal>(&input))
        reject(*error);
    if (auto* result = std::get_if<T>(&input))
        return std::move(*result);
    reject(refusal(reason::prefab_state_unreadable));
}

effective_product_source make_source(const std::shared_ptr<const sealed_effective_context>& context,
                                     const effective_product_request& request) {
    if (request.native)
        return annotation_geometry(
            composed_source::build(map_lease::of(request.native), context->source(), context, request.native_rows));
    return annotation_geometry(effective_source::build(context->source(), context));
}

std::vector<std::string_view> live_ids(const effective_seats& seats) {
    std::vector<std::string_view> result;
    result.reserve(seats.placements.size());
    for (const auto& row : seats.placements)
        result.push_back(row.id);
    return result;
}

template <typename T> std::span<const T> selected(const std::optional<std::span<const T>>& rows) noexcept {
    return rows.value_or(std::span<const T>{});
}

std::optional<effective_authored_water> selected_water(const effective_authored_rows& rows, bool empty_set) {
    const auto media = selected(rows.water_media);
    const auto bodies = selected(rows.water_bodies);
    if (media.empty() && bodies.empty() && !empty_set)
        return std::nullopt;
    return effective_authored_water{media, bodies};
}

} // namespace

effective_product_result build_effective_product(std::shared_ptr<const effective_context> initial,
                                                 const effective_product_request& request) noexcept {
    try {
        if (!initial)
            return refusal(reason::prefab_state_unreadable);
        const auto& enumeration = initial->enumeration();
        auto source = make_source(initial->sealed(), request);
        std::vector<std::string_view> hashes;
        for (const auto* root : enumeration.assets->graph().roots())
            hashes.push_back(root->sha256);
        auto seating = require(resolve_effective_seats(enumeration, source, hashes, request.limits, request.admission));
        if (request.product_rows)
            request.product_rows->reserve(128U * seating.placements.size() + 16U * seating.placement_tags.size() +
                                          96U * enumeration.transforms.size());
        std::span<const standalone_transform> transforms = enumeration.transforms;
        auto context = std::move(initial);
        if (!seating.supports.empty()) {
            transforms = seating.seated_transforms;
            context = require(rebuild_effective_context(context, transforms));
            source = make_source(context->sealed(), request);
        }
        auto product = std::unique_ptr<effective_product>(new effective_product(context->sealed(), std::move(source)));
        auto& output = *product;
        const auto& authored = enumeration.authored;
        output.annotations_ =
            require(build_effective_annotation_geometry({selected_water(authored, request.authored_water_present),
                                                         selected(authored.lights), enumeration.children, transforms}));
        const auto candidates =
            require(capture_effective_markers(selected(authored.markers), selected(authored.transforms),
                                              selected(authored.transfers), enumeration.children));
        output.markers_ =
            require(resolve_effective_markers(candidates, output.source_, hashes, request.limits, request.admission));
        const auto live = live_ids(seating);
        const auto instances = authored.instances.value_or(effective_authored_instances{});
        const auto transfers = selected(authored.transfers);
        const auto* map_roofs = authored.map_roofs;
        const effective_roof_input roof_input{
            {},        selected(authored.roof_links), selected(authored.roof_groups), {}, {}, {}, enumeration.children,
            transforms};
        std::optional<scene_acquisition_admission::workspace> roof_draft;
        if (request.product_rows) {
            roof_draft.emplace(request.product_rows->subscope());
            roof_draft->reserve(roof_draft_bytes(roof_input));
        }
        output.roof_ = require(build_effective_roof_intent(roof_input));
        std::ranges::sort(output.annotations_.lights, ordinal_less{}, [](const auto& light) { return light.value.id; });
        auto roofs = enumeration.roofs;
        if (seating.seated_transforms.empty())
            output.transforms_.assign(transforms.begin(), transforms.end());
        context.reset();
        const auto kept = request.construction ? scene_kept_geometry(output.context()) : 0;
        if (request.construction) {
            request.construction->keep(kept);
            request.construction->reserve(roof_capture_workspace(*roofs));
        }
        std::optional<scene_acquisition_admission::workspace> roof_work;
        if (request.product_rows) {
            roof_work.emplace(request.product_rows->subscope());
            const auto own =
                map_roofs ? std::ranges::count_if(live, [&](auto id) { return map_roofs->is_roof(id); }) : 0;
            roof_work->reserve(64U * (captured_roof_count(*roofs) + static_cast<std::uint64_t>(own)));
        }
        output.roof_.roofs = materialize_effective_roofs(*roofs);
        if (map_roofs)
            select_scene_roofs(output.roof_.roofs, *map_roofs, live);
        else
            select_roof_inventory(output.roof_.roofs, instances, transfers, live);
        auto checked = validate_effective_annotations(output.roof_.view(), output.annotations_.lights,
                                                      output.markers_.intent, live, output.context().source().patches);
        if (auto* error = std::get_if<findings_refusal>(&checked))
            return std::move(*error);
        if (auto* error = std::get_if<refusal>(&checked))
            return std::move(*error);
        output.annotation_digest_ = require(
            effective_annotations_digest(output.roof_.view(), output.annotations_.lights, output.markers_.markers));
        const auto final_roof_bytes = output.roof_.publication_bytes();
        if (roof_work)
            roof_work->reserve(final_roof_bytes);
        output.roof_.seal_roofs(live);
        roof_draft.reset();
        roofs.reset();
        if (request.construction)
            request.construction->keep(kept);
        if (roof_work && request.product_rows) {
            roof_work->keep(final_roof_bytes);
            roof_work->transfer_to(*request.product_rows, final_roof_bytes);
        }
        auto paint = compile_effective_paint(output.context(), output.source_, request.limits, request.prepared_bytes,
                                             request.scene_faces, request.admission);
        if (auto* error = std::get_if<paint_capacity_refusal>(&paint))
            return std::move(*error);
        if (auto* error = std::get_if<refusal>(&paint))
            return std::move(*error);
        auto* paint_rows = std::get_if<std::vector<paint_region_set>>(&paint);
        if (!paint_rows)
            return refusal(reason::prefab_state_unreadable);
        output.paint_ = std::move(*paint_rows);
        output.seating_ = std::move(seating);
        output.prepare_membership_and_plants();
        if (request.construction && request.product_rows)
            request.construction->transfer_to(*request.product_rows, kept);
        return std::shared_ptr<const effective_product>(std::move(product));
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
