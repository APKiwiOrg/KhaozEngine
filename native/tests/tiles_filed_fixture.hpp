#pragma once

#include "common/fp_scope.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_product_fixture.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/tiles/byte_codec.hpp"
#include "worlddata/tiles/catalog_copy.hpp"
#include "worlddata/tiles/format_copy.hpp"
#include "worlddata/tiles/region_source.hpp"
#include "worlddata/tiles/tile_math.hpp"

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

    /// The file holds one object, ten tiles into the region on both axes.
    void install(tiles::region_coord region) {
        const auto body = body_text(region);
        const fp::FpScope scope;
        REQUIRE(tiles::stage_region(owner, scope, lineage, {body, "body", region}, info, refusal) == KHAOZ_OK);
        CHECK(tiles::state_of(*owner.lease_current(), region) == KHAOZ_TILES_RESIDENT);
        if (std::ranges::find(loaded_, region) == loaded_.end())
            loaded_.push_back(region);
    }

    [[nodiscard]] product_input content() const {
        const auto read = owner.lease_current();
        const auto* metadata = tiles::tile_part<tiles::manifest>(*read, tiles::manifest_kind);
        const auto* geometry = tiles::tile_part<tiles::manifest>(*read, tiles::geometry_kind);
        REQUIRE((metadata && geometry));
        product_input input;
        input.header = *metadata;
        input.header.source_name = std::string{};
        input.header.plane_count = geometry->plane_count;
        input.header.tile_size = geometry->tile_size;
        input.header.plane_height = geometry->plane_height;
        if (const auto* foliage = tiles::tile_part<tiles::manifest>(*read, tiles::foliage_kind)) {
            input.header.foliage_layers = foliage->foliage_layers;
            input.header.foliage_action = foliage->foliage_action;
        }
        if (const auto* clearance = tiles::tile_part<tiles::manifest>(*read, tiles::clearance_kind)) {
            input.header.clearance = clearance->clearance;
            input.header.clearance_action = clearance->clearance_action;
        }
        auto& sources = input.header.regions.emplace();
        for (const auto entry : tiles::known_regions(*read)) {
            const auto* source = tiles::tile_part<tiles::source_hash>(*read, tiles::source_kind, entry.coord());
            REQUIRE(source);
            sources.emplace_back(tiles::manifest_region{entry.key.x, entry.key.z, source->text});
        }
        for (const auto coord : loaded_) {
            const auto* body = tiles::find_region(*read, coord);
            REQUIRE(body);
            input.residents.push_back(copy_region(*body));
        }
        if (const auto* selected = tiles::catalog(*read))
            input.catalog = selected->rows();
        return input;
    }

    [[nodiscard]] tiles::catalog_request catalog(bool active = true) { return {owner, lineage, info, refusal, active}; }

    /// The next source of the catalog that is being read.
    void append(std::string_view text) {
        const void* bytes = text.data();
        khaoz_tiles_catalog_source source{};
        source.byte_size = static_cast<std::uint32_t>(sizeof(source));
        source.abi_version = khaoz_native_abi_version();
        source.bytes = static_cast<const std::uint8_t*>(bytes);
        source.count = static_cast<std::uint32_t>(text.size());
        const fp::FpScope scope;
        REQUIRE(tiles::append_catalog(catalog(), scope, 0, &source) == KHAOZ_OK);
    }

    [[nodiscard]] khaoz_tiles_read_context context() const {
        return {static_cast<std::uint32_t>(sizeof(khaoz_tiles_read_context)), khaoz_native_abi_version(), lineage,
                info.binding};
    }

    static constexpr std::uint64_t lineage = 45;
    worlddata::document owner;

  private:
    static std::string key_text(tiles::region_coord region) {
        return R"("rx":)" + std::to_string(region.rx) + R"(,"rz":)" + std::to_string(region.rz);
    }
    static std::string body_text(tiles::region_coord region) {
        const auto at = [](std::int32_t axis) {
            return std::to_string(tiles::wrap_multiply(axis, tiles::region_edge) + 10);
        };
        return "{" + key_text(region) + R"(,"planes":[null],"objects":[{"id":1,"archetypeId":"post","x":)" +
               at(region.rx) + R"(,"z":)" + at(region.rz) + "}]}";
    }

    khaoz_tiles_publication_info info{};
    tiles::refusal_detail refusal;
    std::vector<tiles::region_coord> loaded_;
};

} // namespace khaoz::test
