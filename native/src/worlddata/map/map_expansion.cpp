#include "map_expansion.hpp"

#include "map_expansion_input.hpp"
#include "map_foliage_owners.hpp"
#include "numeric_ownership.hpp"
#include "prefab_document_rules.hpp"
#include "root_digest.hpp"
#include "verified_assets.hpp"
#include "world_hash.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <new>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

template <typename T> T admitted(std::variant<T, refusal> value) {
    if (const auto* failed = std::get_if<refusal>(&value))
        reject(*failed);
    return std::move(std::get<T>(value));
}

struct expansion_rows {
    explicit expansion_rows(std::shared_ptr<const map_expansion_input> content) : input(std::move(content)) {}

    [[nodiscard]] const map_root& root() const noexcept { return *input->lease.picture().root; }

    template <typename Visit> void each_placement(Visit visit) const {
        const auto tile = [&](const map_tile_lists& lists) {
            if (!lists.placements)
                refuse_unreadable();
            for (const auto& row : *lists.placements) {
                if (!row)
                    refuse_unreadable();
                visit(lists, *row);
            }
        };
        if (input->whole)
            tile(*input->whole);
        else
            for (const auto& source_tile : input->tiles)
                tile(source_tile->lists);
    }

    [[nodiscard]] prefab_expansion_work count(const verified_assets& assets,
                                              const prefab_expansion_limits& limits) const {
        std::vector<prefab_inventory_placement> placements_for_count;
        each_placement([&](const map_tile_lists& lists, const map_tile_placement& row) {
            placements_for_count.push_back({lists.view(row.id).value_or(""), lists.view(row.asset_id).value_or(""),
                                            row.support_binding.has_value()});
        });
        return admitted(count_prefab_inventory({root(), assets, placements_for_count, tiled_patches()}, limits));
    }

    [[nodiscard]] std::vector<prefab_identity_placement> identity_placements() const {
        std::vector<prefab_identity_placement> result;
        each_placement([&](const map_tile_lists& lists, const map_tile_placement& row) {
            result.push_back({lists.view(row.id).value_or(""), row.numeric_id});
        });
        return result;
    }

    [[nodiscard]] std::optional<std::span<const effective_authored_patch>> tiled_patches() const noexcept {
        if (input->whole)
            return std::nullopt;
        return patch_rows();
    }

    [[nodiscard]] std::span<const effective_authored_patch> patch_rows() const noexcept {
        return input->patches ? std::span(input->patches->rows) : std::span<const effective_authored_patch>{};
    }

    [[nodiscard]] std::vector<prefab_identity_record> indexed_records() const {
        std::vector<prefab_identity_record> result;
        if (root().prefabs())
            for (const auto& row : patch_rows())
                for (const auto& record : row.patch->data().records)
                    result.push_back({record.id, row.patch->data().key});
        return result;
    }

    [[nodiscard]] std::string fingerprint() const {
        std::vector<patch_digest> digests;
        std::vector<root_tile> tile_hashes;
        std::vector<std::size_t> empty_tiles;
        auto tiles = root().tiles();
        if (input->whole) {
            tile_hashes = admitted(hash_document_tiles(root(), *input->whole));
            tiles = tile_hashes;
            const auto patches = root().patches();
            digests.reserve(patches.size());
            for (std::size_t at = 0; at < patches.size(); ++at) {
                const auto& hash = root().patch_digests()[at];
                if (const auto* failed = std::get_if<refusal>(&hash))
                    reject(*failed);
                digests.push_back({patches[at].data().key, std::get<digest256>(hash)});
            }
            std::ranges::sort(digests, surface_detail::key_less{}, &patch_digest::key);
        } else {
            for (std::size_t at = 0; at < input->tiles.size(); ++at) {
                const auto& lists = input->tiles[at]->lists;
                if (lists.placements && lists.placements->empty() && lists.spawns && lists.spawns->empty() &&
                    lists.player_spawns && lists.player_spawns->empty() && lists.sculpt.empty())
                    empty_tiles.push_back(at);
            }
            const auto patches = patch_rows();
            digests.reserve(patches.size());
            for (const auto& row : patches) {
                if (!row.digest)
                    refuse_unreadable();
                digests.push_back({row.patch->data().key, *row.digest});
            }
        }
        const fp::FpScope scope;
        value_reading reading{scope, {}};
        return source_fingerprint(root(), tiles, empty_tiles, digests, reading);
    }

    std::shared_ptr<const map_expansion_input> input;
    std::vector<prefab_placement> placements;
};

std::string_view root_digest_for(const map_root& root) {
    if (const auto* failed = std::get_if<digest_refusal>(&root.native_digest()))
        reject(*failed->detail);
    if (const auto* value = std::get_if<std::string>(&root.native_digest()))
        return *value;
    refuse_unreadable();
}

complete_map_expansion_result expand(std::shared_ptr<const map_expansion_input> input,
                                     const std::shared_ptr<const verified_assets>& assets,
                                     const complete_map_expansion_options& request) {
    if (!assets || !input)
        return refusal(reason::prefab_state_unreadable);
    auto rows = std::make_shared<expansion_rows>(std::move(input));
    const auto& root = rows->root();
    static_cast<void>(rows->count(*assets, request.prefab_limits));
    auto prepared = prepare_prefab_document(root, assets, request.partial, rows->tiled_patches(),
                                            request.prefab_limits.maximum.children);
    if (auto* error = std::get_if<prefab_child_refusal>(&prepared)) {
        if (auto* first = std::get_if<refusal>(error))
            return std::move(*first);
        return std::move(std::get<findings_refusal>(*error));
    }
    const auto placements = rows->identity_placements();
    if (auto error = validate_prefab_identity(root, placements, rows->indexed_records()))
        return std::move(*error);
    if (request.partial) {
        auto error = refusal(reason::complete_document_required).operation("Expand");
        if (const auto& id = root.id())
            error.document_id(std::string_view(*id));
        return error;
    }
    auto numeric = admitted(validate_numeric_ownership(root, placements));
    if (numeric.findings)
        return std::move(*numeric.findings);

    rows->placements.reserve(placements.size());
    rows->each_placement([&](const map_tile_lists& lists, const map_tile_placement& row) {
        rows->placements.push_back(effective_placement(lists, row));
    });
    effective_enumeration_options options;
    options.root_digest = root_digest_for(root);
    options.authored.backing = rows;
    options.authored.placements = rows->placements;
    options.authored.geometry.patches = rows->tiled_patches();
    options.authored.geometry.backing = rows->input->patches;
    options.checked_bases = std::move(std::get<std::shared_ptr<const prefab_document::prefab_base_cache>>(prepared));
    auto enumeration = admitted(enumerate_effective_children(rows->input->lease.picture().root, assets, options));
    auto kept = request.keep_enumeration ? enumeration : nullptr;
    auto context = admitted(build_effective_context(std::move(enumeration)));
    auto product = build_effective_product(
        std::move(context),
        {.native = {}, .limits = request.query_limits, .authored_water_present = root.water() != nullptr});
    if (auto* error = std::get_if<refusal>(&product))
        return std::move(*error);
    if (auto* error = std::get_if<findings_refusal>(&product))
        return std::move(*error);
    if (auto* error = std::get_if<paint_capacity_refusal>(&product))
        return std::move(*error);
    complete_map_expansion result{std::move(std::get<std::shared_ptr<const effective_product>>(product)),
                                  assets->graph().hash(), std::nullopt, std::move(kept)};
    if (const auto* foliage = root.foliage()) {
        if (request.source_fingerprint)
            result.source_fingerprint = rows->fingerprint();
        if (auto error = effective_foliage_findings(*foliage, *result.product))
            return std::move(*error);
    }
    return result;
}

template <typename Work> complete_map_expansion_result guarded(const Work& work) noexcept {
    try {
        return work();
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    } catch (const std::bad_variant_access&) {
        return refusal(reason::prefab_state_unreadable);
    }
}

} // namespace

prefab_expansion_work count_map_expansion(std::shared_ptr<const map_expansion_input> input,
                                          const std::shared_ptr<const verified_assets>& assets,
                                          const prefab_expansion_limits& limits) {
    if (!assets || !input)
        reject(refusal(reason::prefab_state_unreadable));
    return expansion_rows(std::move(input)).count(*assets, limits);
}

complete_map_expansion_result expand_map_input(std::shared_ptr<const map_expansion_input> input,
                                               const std::shared_ptr<const verified_assets>& assets,
                                               const complete_map_expansion_options& request) noexcept {
    return guarded([&] { return expand(std::move(input), assets, request); });
}

complete_map_expansion_result expand_map_document(map_lease lease, const std::shared_ptr<const verified_assets>& assets,
                                                  const complete_map_expansion_options& request) noexcept {
    return guarded([&] {
        // The order of the refusals of C#: without assets nothing of the map is read.
        return expand(assets ? load_expansion_input(std::move(lease), request.partial) : nullptr, assets, request);
    });
}

} // namespace khaoz::worlddata::map
