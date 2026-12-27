#pragma once

#include "tiles_handover_fixture.hpp"
#include "tiles_product_delta.hpp"

#include <cstdint>
#include <ranges>
#include <vector>

namespace khaoz::test {

/// Shows a whole world, sending only the parts and regions that changed.
class product_document {
  public:
    [[nodiscard]] khaoz_worldstore_token token() const noexcept { return doc_.token(); }

    [[nodiscard]] product_publication publish(const product_input& input) {
        REQUIRE((input.all_residents && input.header_covered && input.catalog_covered));
        handover_rows rows;
        {
            const auto base = doc_.writer().lease_current();
            add_changed_parts(rows, input, *base);
            add_changed_regions(rows, input, *base);
        }
        const auto& desc = rows.desc;
        if (rows.regions.empty() && !desc.header && !desc.foliage && !desc.clearance && !desc.index && !desc.catalogs)
            return {doc_.token(), doc_.newest()};
        auto result = doc_.prepare(rows, static_cast<std::uint32_t>(input.residents.size()));
        doc_.publish(result);
        check_membership(input, *result.snapshot);
        return result;
    }

    [[nodiscard]] product_publication publish_drafted(const product_input& input) {
        auto legal = input;
        std::vector<const region_draft*> malformed;
        const auto planes = static_cast<std::size_t>(std::max(input.header.plane_count, 1));
        legal.header.plane_count = static_cast<std::int32_t>(planes);
        for (std::size_t i = 0; i < legal.residents.size(); ++i) {
            auto& body = legal.residents[i];
            bool changed = body.planes.size() != planes || !body.objects_covered || !body.markers_covered;
            body.planes.resize(planes);
            for (auto& plane : body.planes)
                tiles::each_layer([&](tiles::layer_row, auto member) {
                    auto& values = plane.*member;
                    if (values && values->size() != 4096) {
                        values.reset();
                        changed = true;
                    }
                });
            if (changed)
                malformed.push_back(&input.residents[i]);
        }
        if (malformed.empty() && legal.header.plane_count == input.header.plane_count)
            return publish(input);
        static_cast<void>(publish(legal));
        auto& writer = doc_.writer();
        constexpr auto cause = worlddata::change_cause::edit;
        for (const auto* body : malformed)
            writer.draft<tiles::region_block>(tiles::tile_key(tiles::region_kind, body->coord), cause) =
                store_region(*body);
        if (legal.header.plane_count != input.header.plane_count)
            writer.draft<tiles::tile_block<tiles::manifest>>(tiles::tile_key(tiles::geometry_kind), cause)
                .value.plane_count = input.header.plane_count;
        static_cast<void>(writer.publish());
        return {doc_.token(), doc_.abandon()};
    }

  private:
    static void check_membership(const product_input& input, const worlddata::version& snapshot) {
        const auto* order = tiles::tile_part<std::vector<tiles::region_coord>>(snapshot, tiles::order_kind);
        REQUIRE(order);
        CHECK(std::ranges::equal(*order, input.residents, {}, std::identity{}, &region_draft::coord));
        CHECK(static_cast<std::size_t>(std::ranges::distance(tiles::loaded_regions(snapshot))) ==
              input.residents.size());
        CHECK(static_cast<std::size_t>(std::ranges::distance(tiles::known_regions(snapshot))) ==
              tiles::required_row(input.header.regions).size());
    }

    handover_document doc_;
};

} // namespace khaoz::test
