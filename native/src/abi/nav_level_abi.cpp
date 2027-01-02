#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "nav_piece_input.hpp"
#include "worlddata/nav/leg_level.hpp"
#include "worlddata/nav/path_world_store.hpp"
#include "worlddata/nav/world_handles.hpp"

namespace {
using namespace khaoz::worlddata::nav;

/// A missing block only matters while nothing else has said yes.
khaoz_nav_world_verdict verdict_of(const level_columns& columns, level_answer said) noexcept {
    if (const auto place = columns.lacking(); place && said != level_answer::yes)
        return {{{place->x, place->z}, 1}, KHAOZ_NAV_VERDICT_BLOCK, {}};
    return {{}, static_cast<uint8_t>(said), {}};
}

/// Does the work of a call on the stands of a view, or on those that a drop holds.
template <class Work> khaoz_status on_levels(khaoz_worldstore_token token, Work work) {
    world_view view;
    const auto status = acquire_world(token, view);
    if (status == KHAOZ_OK) {
        work(level_columns(*view.owner, view.body));
        return KHAOZ_OK;
    }
    if (status != KHAOZ_ERROR_WRONG_KIND)
        return status;
    std::shared_ptr<const world_hold> drop;
    if (const auto held = acquire_drop(token, drop); held != KHAOZ_OK)
        return held;
    const auto list = drop->stream()->current();
    work(level_columns(*list, drop->body(), drop->blocks()));
    return KHAOZ_OK;
}

std::optional<node> node_of(khaoz_nav_stand stand) noexcept {
    return stand.rank < KHAOZ_NAV_NO_RANK ? std::optional(node{static_cast<int32_t>(stand.rank), stand.x, stand.z})
                                          : std::nullopt;
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_nav_world_check_levels(khaoz_worldstore_token view, const khaoz_nav_leg_body* bodies,
                                                     uint32_t count, khaoz_nav_world_verdict* on_level) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array outputs{output_range(on_level, count)};
        if (!outputs[0].valid || !apart(bodies, count, outputs))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (!std::ranges::all_of(std::span(bodies, count), [](const auto& body) {
                return body.from.rank <= KHAOZ_NAV_NO_RANK && body.close_missing <= 1 &&
                       std::ranges::all_of(body.reserved, [](uint8_t byte) { return byte == 0; });
            }))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        return on_levels(view, [&](level_columns columns) {
            for (uint32_t i = 0; i < count; ++i) {
                const auto& [from, begin_x, begin_z, to, feet, close_missing, reserved] = bodies[i];
                const auto before = node_of(from);
                const auto end = node_of(to.stand);
                const auto begin = before ? ground_point{} : ground_point{begin_x, begin_z};
                columns.ask_again();
                columns.close_missing(close_missing != 0);
                const auto said =
                    end ? on_leg_level(columns, {before, begin, *end, to.new_level != 0}, feet) : level_answer::no;
                on_level[i] = verdict_of(columns, said);
            }
        });
    });
}

khaoz_status KHAOZ_CALL khaoz_nav_world_stands_under(khaoz_worldstore_token view, const khaoz_nav_vector* feet,
                                                     uint32_t count, khaoz_nav_stand* stands,
                                                     khaoz_nav_world_verdict* found) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array outputs{output_range(stands, count), output_range(found, count)};
        if (!outputs[0].valid || !outputs[1].valid || outputs[0].intersects(outputs[1]) || !apart(feet, count, outputs))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        return on_levels(view, [&](level_columns columns) {
            for (uint32_t i = 0; i < count; ++i) {
                columns.ask_again();
                const auto under = stand_under(columns, feet[i]);
                stands[i] = under ? khaoz_nav_stand{under->x, under->z, static_cast<uint32_t>(under->layer)}
                                  : khaoz_nav_stand{0, 0, KHAOZ_NAV_NO_RANK};
                found[i] = verdict_of(columns, under ? level_answer::yes : level_answer::no);
            }
        });
    });
}
