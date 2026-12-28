#include "tiles_world_replay.hpp"

#include <algorithm>
#include <utility>

namespace khaoz::worlddata::tiles::trace {

static bool can_handover_trace_world(const tile_command& step, const test::product_input& input) {
    CAPTURE(step.input.step);
    const auto plane_mismatch = [&](const test::region_draft& row) {
        return row.planes.empty() || !std::cmp_equal(row.planes.size(), input.header.plane_count);
    };
    const auto missized_layer = [](const test::region_draft& row) {
        return std::ranges::any_of(row.planes, [](const region_plane& plane) {
            bool missized = false;
            each_layer([&](layer_row, auto member) {
                const auto& values = plane.*member;
                missized = missized || (values && values->size() != 4096);
            });
            return missized;
        });
    };
    const auto duplicate = [&](const test::region_draft& row) {
        return std::ranges::any_of(required_row(input.header.regions), [&](const auto& slot) {
            const auto& listed = required_row(slot);
            return region_coord{listed.rx, listed.rz} == row.coord;
        });
    };
    const bool wrong_plane_count = std::ranges::any_of(input.residents, plane_mismatch);
    const bool wrong_layer_size = std::ranges::any_of(input.residents, missized_layer);
    const bool loaded_and_known = std::ranges::any_of(input.residents, duplicate);
    const bool incompatible = wrong_plane_count || wrong_layer_size || loaded_and_known;
    if (incompatible) {
        CAPTURE(wrong_plane_count);
        CAPTURE(wrong_layer_size);
        CAPTURE(loaded_and_known);
        test::handover_document doc;
        test::handover_rows rows;
        rows.set_parts(input);
        for (const auto& source : required_row(input.header.regions))
            rows.add_known(required_row(source));
        for (const auto& loaded : input.residents)
            rows.add_loaded(loaded);
        const auto handover = rows.records({}, static_cast<std::uint32_t>(input.residents.size()));
        khaoz_tiles_publication_info info{};
        khaoz_worldstore_lease_info lease{};
        khaoz_tiles_refusal refusal{};
        const auto status = khaoz_tiles_prepare_version(doc.token(), &handover, &info, &lease, &refusal);
        test::RetainedLease held;
        held.token = lease.lease;
        if (wrong_layer_size || loaded_and_known) {
            CHECK(status == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.present == 0);
        } else {
            const auto first = std::ranges::find_if(input.residents, plane_mismatch);
            REQUIRE(first != input.residents.end());
            if (std::cmp_equal(first->planes.size(), input.header.plane_count)) {
                CHECK(status == KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(refusal.present == 0);
            } else {
                CHECK(status == KHAOZ_OK);
                CHECK(refusal.present == 1);
                CHECK(refusal.reason == KHAOZ_TILES_REASON_REGION_PLANE_COUNT_MISMATCH);
                CHECK(refusal.rx == first->coord.rx);
                CHECK(refusal.rz == first->coord.rz);
            }
        }
        CHECK(lease.lease == 0);
        if (refusal.detail)
            khaoz_tiles_release_refusal(refusal.detail);
        return false;
    }
    return true;
}

test::product_publication publish_trace_world(const tile_command& step, const test::product_input& input,
                                              test::product_document& document) {
    return can_handover_trace_world(step, input) ? document.publish(input) : document.publish_drafted(input);
}

} // namespace khaoz::worlddata::tiles::trace
