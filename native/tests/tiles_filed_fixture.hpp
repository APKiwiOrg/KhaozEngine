#pragma once

#include "common/fp_scope.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_product_fixture.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/tiles/byte_codec.hpp"
#include "worlddata/tiles/catalog_copy.hpp"
#include "worlddata/tiles/format_copy.hpp"
#include "worlddata/tiles/patch.hpp"

#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::test {

/// A document that both writers of region bodies can change. Its regions are read from format 1 files.
class filed_world {
  public:
    explicit filed_world(const std::vector<tiles::region_coord>& regions) {
        std::string rows;
        for (const auto region : regions) {
            const auto body = body_text(region);
            rows += (rows.empty() ? "{" : ",{") + key_text(region) + R"(,"hash":")" +
                    tiles::digest_hex(worlddata::sha256(std::as_bytes(std::span(body)))) + R"("})";
        }
        const auto manifest = R"({"formatVersion":1,"id":"w","planeCount":1,"regions":[)" + rows + "]}";
        const fp::FpScope scope;
        REQUIRE(tiles::stage_manifest(owner, scope, lineage,
                                      {tiles::manifest_input_tag::original, manifest, "world.json"}, info,
                                      refusal) == KHAOZ_OK);
    }

    /// The file holds one object at (10, 10).
    void install(tiles::region_coord region) {
        const auto body = body_text(region);
        const fp::FpScope scope;
        REQUIRE(tiles::stage_region(owner, scope, lineage, {body, "body", region}, info, refusal) == KHAOZ_OK);
    }

    [[nodiscard]] tiles::catalog_request catalog(bool active = true) { return {owner, lineage, info, refusal, active}; }

    /// The next source of the catalog that is being read.
    void append(std::string_view text) {
        const void* bytes = text.data();
        khaoz_tiles_catalog_source source{};
        source.byte_size = static_cast<std::uint32_t>(sizeof(source));
        source.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        source.bytes = static_cast<const std::uint8_t*>(bytes);
        source.count = static_cast<std::uint32_t>(text.size());
        const fp::FpScope scope;
        REQUIRE(tiles::append_catalog(catalog(), scope, 0, &source) == KHAOZ_OK);
    }

    [[nodiscard]] khaoz_tiles_read_context context() const {
        return {static_cast<std::uint32_t>(sizeof(khaoz_tiles_read_context)), KHAOZ_NATIVE_ABI_VERSION, lineage,
                info.binding};
    }

    static constexpr std::uint64_t lineage = 45;
    worlddata::document owner;

  private:
    static std::string key_text(tiles::region_coord region) {
        return R"("rx":)" + std::to_string(region.rx) + R"(,"rz":)" + std::to_string(region.rz);
    }
    static std::string body_text(tiles::region_coord region) {
        return "{" + key_text(region) + R"(,"planes":[null],"objects":[{"id":1,"archetypeId":"post","x":10,"z":10}]})";
    }

    khaoz_tiles_publication_info info{};
    tiles::refusal_detail refusal;
};

struct region_change {
    tiles::region_coord region;
    khaoz_tiles_action action;
    std::optional<region_draft> body;
    khaoz_worldstore_change_cause cause = KHAOZ_WORLDSTORE_EDIT;
};

/// A part says nothing about the rest of the world. A whole world has one plane and only the residents it lists.
enum class patch_scope : std::uint8_t { part, whole };

/// A live patch of the listed regions that keeps the catalog.
inline worlddata::version_lease patch_regions(worlddata::document& owner, const std::vector<region_change>& changes,
                                              patch_scope scope = patch_scope::part) {
    const auto bytes_of = [](const std::string& text) {
        const void* bytes = text.data();
        return static_cast<const std::uint8_t*>(bytes);
    };
    const bool whole = scope == patch_scope::whole;
    const auto base = owner.lease_current();
    const auto& state = *tiles::admission_of(*base);
    std::vector<std::string> bodies;
    bodies.reserve(changes.size());
    std::vector<khaoz_tiles_patch_region> rows;
    std::uint32_t ordinal = 0;
    for (const auto& change : changes) {
        auto& row = rows.emplace_back();
        row.rx = change.region.rx;
        row.rz = change.region.rz;
        row.action = static_cast<std::uint8_t>(change.action);
        row.cause = static_cast<std::uint8_t>(change.cause);
        if (whole && base->find(tiles::tile_key(tiles::source_kind, change.region)))
            row.source_action = static_cast<std::uint8_t>(KHAOZ_TILES_REMOVE);
        if (!change.body)
            continue;
        const auto& encoded = bodies.emplace_back(tiles::encode_region_rows(store_region(*change.body)));
        row.rows = bytes_of(encoded);
        row.row_bytes = static_cast<std::uint32_t>(encoded.size());
        row.ordinal = ordinal++;
    }
    khaoz_tiles_patch_desc desc{};
    desc.byte_size = static_cast<std::uint32_t>(sizeof(desc));
    desc.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    desc.lineage = state.lineage;
    desc.expected_base = base->generation();
    desc.prior_binding = state.binding;
    desc.tag = KHAOZ_TILES_TRUSTED_LIVE;
    desc.regions = rows.data();
    desc.region_count = static_cast<std::uint32_t>(rows.size());
    const auto header = tiles::encode_manifest_rows(empty_world().header);
    if (whole) {
        desc.all_residents = desc.has_order_cause = desc.catalog_covered = 1;
        desc.order_cause = KHAOZ_WORLDSTORE_EDIT;
        desc.header = bytes_of(header);
        desc.header_bytes = static_cast<std::uint32_t>(header.size());
    }
    khaoz_tiles_publication_info info{};
    tiles::refusal_detail refusal;
    const fp::FpScope fp_scope;
    REQUIRE(tiles::apply_patch(owner, fp_scope, {state.lineage, desc, info}, refusal) == KHAOZ_OK);
    REQUIRE_FALSE(refusal.admission_reason);
    return owner.lease_current();
}

} // namespace khaoz::test
