#include "map_window_oracle.hpp"

#include "worlddata/map/effective_acquire.hpp"
#include "worlddata/map/generation_files.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scene_effective_input.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <concepts>
#include <cstdint>
#include <limits>
#include <memory>
#include <span>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace map_window_oracle {
namespace {

constexpr auto limit = std::numeric_limits<std::int32_t>::max();

template <typename T, typename... Types> T accepted(std::variant<Types...> answer) {
    if constexpr ((std::same_as<Types, refusal> || ...)) {
        if (const auto* detail = std::get_if<refusal>(&answer))
            FAIL("Whole input refused, reason "
                 << static_cast<unsigned>(detail->reason) << ", field " << detail->field_path().view() << ", surface "
                 << detail->surface_id().view() << ", record " << detail->record_id().view());
    }
    REQUIRE(std::holds_alternative<T>(answer));
    return std::get<T>(std::move(answer));
}

scene_native_input hold_every_patch(const std::shared_ptr<const map_lease>& lease) {
    const auto files = accepted<generation_files>(generation_files::open(map_lease::of(lease)));
    scene_native_input result{lease, {}, {}};
    for (const auto& surface : lease->picture().surfaces)
        result.surfaces.push_back(&surface);
    const auto& directories = files.index().directory();
    page_account account{};
    for (std::size_t directory_number = 0; directory_number < directories.size(); ++directory_number) {
        const auto directory =
            accepted<std::shared_ptr<const directory_content>>(files.directory(directory_number, account));
        for (std::size_t page_number = 0; page_number < directory->pages.rows().size(); ++page_number) {
            const auto page = accepted<std::shared_ptr<const index_content>>(
                files.page(directories[directory_number].surface_id, *directory, page_number, account));
            const auto entries = page->entries.rows();
            for (std::size_t patch_number = 0; patch_number < entries.size(); ++patch_number) {
                const auto& entry = entries[patch_number];
                auto payload =
                    accepted<std::shared_ptr<const surface_patch>>(files.patch(entry, page->patches[patch_number]));
                result.patches.push_back({{}, std::move(payload), entry.semantic_sha256});
            }
        }
    }
    std::ranges::sort(result.patches, surface_detail::key_less{},
                      [](const auto& patch) { return patch.payload->data().key; });
    return result;
}

scene_effective_input hold_everything(const std::shared_ptr<const scene_generation>& source, bool composed) {
    std::vector<std::string_view> owners;
    for (const auto& entry : source->contents().owners)
        owners.push_back(entry.first);
    auto merged = accepted<scene_merge_result>(merge_scene_owners(source, owners));
    auto native = hold_every_patch(source->lease_owner());
    REQUIRE(native.patches.size() == source->native().patches.size());
    return make_scene_effective_input(source, std::move(merged), std::move(native), {}, composed);
}

std::shared_ptr<const effective_enumeration> enumerate_whole(const scene_generation& source,
                                                             const scene_effective_input& input) {
    return accepted<std::shared_ptr<const effective_enumeration>>(
        enumerate_effective_children(source.lease().picture().root, source.assets_owner(), input.enumeration));
}

} // namespace

scene_acquisition_limits whole_limits() {
    scene_acquisition_limits limits;
    limits.demand.selected_resources = limit;
    limits.demand.prepared_bytes = std::numeric_limits<std::int64_t>::max();
    limits.demand.foliage = scene_foliage_limits{std::numeric_limits<std::int64_t>::max(), limit, limit, limit, limit};
    limits.patch_scopes = limit;
    limits.prepared_faces = limit;
    return limits;
}

space_query_limits whole_query() {
    return {
        limit, limit, limit, limit, limit, limit, space_refinement_limits{limit, limit, limit, limit, limit, limit}};
}

scene_acquisition_result narrow_scene(const open_map& map, const std::shared_ptr<const scene_generation>& source,
                                      const scene_scope& scope) {
    return acquire_scene(map, source, scope);
}

std::shared_ptr<const effective_product> whole_product(const std::shared_ptr<const scene_generation>& source,
                                                       const space_query_limits& limits, bool composed) {
    const auto input = hold_everything(source, composed);
    const auto& authored = input.enumeration.authored;
    const auto has_water = (authored.water_media && !authored.water_media->empty()) ||
                           (authored.water_bodies && !authored.water_bodies->empty());
    auto enumeration = enumerate_whole(*source, input);
    auto context = accepted<std::shared_ptr<const effective_context>>(build_effective_context(std::move(enumeration)));
    return accepted<std::shared_ptr<const effective_product>>(
        build_effective_product(std::move(context), {.native = composed ? source->lease_owner() : nullptr,
                                                     .limits = limits,
                                                     .authored_water_present = has_water,
                                                     .native_rows = input.native_rows}));
}

std::shared_ptr<const effective_enumeration> whole_layout(const std::shared_ptr<const scene_generation>& source) {
    return enumerate_whole(*source, hold_everything(source, false));
}

scene_acquisition_result whole_scene(const open_map&, const std::shared_ptr<const scene_generation>& source,
                                     const scene_scope& scope) {
    auto query = scope.surfaces;
    query.limits = whole_query();
    return whole_view(source, whole_product(source, query.limits, true), query);
}

scene_acquisition_result whole_view(const std::shared_ptr<const scene_generation>& source,
                                    std::shared_ptr<const effective_product> product, space_scope query) {
    query.limits = whole_query();
    const std::array hashes{product->context().source().digest};
    const acquisition_request request{query, hashes, 2, 2, nullptr, product};
    auto answer =
        std::visit([&](const auto& provider) { return acquire_effective(provider, request); }, product->source());
    if (const auto* refusal_detail = std::get_if<refusal>(&answer)) {
        if (refusal_detail->reason == refusal_reason::geometry_not_representable &&
            refusal_detail->operation().view() == "LocalScope")
            return {scoped_scene_status::not_representable, {}, {}, {}, *refusal_detail, {}};
    }
    auto view = accepted<std::shared_ptr<const scoped_acquisition>>(std::move(answer));
    if (view->view().status == space_acquire_status::not_representable)
        return {scoped_scene_status::not_representable, {}, {}, {}, {}, {}};
    CAPTURE(static_cast<unsigned>(view->view().status));
    REQUIRE(view->view().status == space_acquire_status::complete);
    auto scene =
        std::make_shared<const scoped_scene>(source, std::move(product), std::move(view), nullptr, whole_limits());
    return {scoped_scene_status::complete_for_scope, std::move(scene), {}, {}, {}, {}};
}

} // namespace map_window_oracle
