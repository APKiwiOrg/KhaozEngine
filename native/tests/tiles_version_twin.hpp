#pragma once

#include "tiles_product_fixture.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/tiles/region_source.hpp"
#include "worlddata/tiles/version_facts.hpp"

#include <memory>
#include <utility>
#include <vector>

namespace khaoz::test {

class twin_document {
  public:
    twin_document() { REQUIRE(worlddata::acquire_document(owner_.token, writer_) == KHAOZ_OK); }

    [[nodiscard]] worlddata::document& writer() const noexcept { return *writer_; }
    [[nodiscard]] khaoz_worldstore_token token() const noexcept { return owner_.token; }

    [[nodiscard]] product_publication publish(const product_input& input) const {
        using tiles::tile_key;
        using worlddata::change_cause;
        constexpr auto cause = change_cause::edit;
        REQUIRE((input.all_residents && input.header_covered && input.catalog_covered && !input.same_catalog));
        REQUIRE(writer_->lease_current()->generation() == 0);
        auto& state = writer_->draft<tiles::admission_block>(tile_key(tiles::admission_kind), cause).value;
        state.lineage = 1;
        state.handed_over = true;

        auto& geometry =
            writer_->draft<tiles::tile_block<tiles::manifest>>(tile_key(tiles::geometry_kind), cause).value;
        geometry.tile_size = input.header.tile_size;
        geometry.plane_count = input.header.plane_count;
        geometry.plane_height = input.header.plane_height;
        writer_->draft<tiles::tile_block<tiles::manifest>>(tile_key(tiles::manifest_kind), cause).value = input.header;
        if (input.header.foliage_action == tiles::block_action::replace)
            writer_->draft<tiles::tile_block<tiles::manifest>>(tile_key(tiles::foliage_kind), cause).value =
                input.header;
        if (input.header.clearance_action == tiles::block_action::replace)
            writer_->draft<tiles::tile_block<tiles::manifest>>(tile_key(tiles::clearance_kind), cause).value =
                input.header;

        for (const auto& item : tiles::required_row(input.header.regions)) {
            const auto& stored = tiles::required_row(item);
            const auto key = tile_key(tiles::source_kind, {stored.rx, stored.rz});
            writer_->draft<tiles::tile_block<tiles::source_hash>>(key, cause).value = {stored.hash, false};
        }
        auto& order =
            writer_->draft<tiles::tile_block<std::vector<tiles::region_coord>>>(tile_key(tiles::order_kind), cause)
                .value;
        bool strays = false;
        for (const auto& draft : input.residents) {
            auto body = tiles::store_region(draft);
            strays = strays || tiles::holds_stray(body);
            order.push_back(body.coord);
            writer_->draft<tiles::region_block>(tile_key(tiles::region_kind, body.coord), cause) = std::move(body);
        }
        if (strays)
            writer_->draft<tiles::tile_block<tiles::stray_objects>>(tile_key(tiles::strays_kind), cause);
        if (input.catalog) {
            const auto bytes = tiles::encode_catalog_rows(*input.catalog);
            auto& rows = writer_->draft<tiles::catalog_block>(tile_key(tiles::catalog_kind), cause);
            REQUIRE(tiles::decode_catalog_rows(bytes, rows));
        }
        const auto snapshot = writer_->publish();
        const auto selection = input.catalog ? KHAOZ_TILES_COMPLETE : KHAOZ_TILES_NONE;
        const std::uint64_t binding = input.catalog ? snapshot->generation() : 0;
        return {owner_.token, {1, snapshot->generation(), binding, static_cast<std::uint32_t>(selection), 0}};
    }

  private:
    OwnedWorldDocument owner_;
    std::shared_ptr<worlddata::document> writer_;
};

} // namespace khaoz::test
