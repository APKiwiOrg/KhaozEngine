#pragma once

#include "fp_test_environment.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_product_fixture.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <span>
#include <string>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

/// Clearance plans through their exports.
namespace khaoz::test {

struct prepared {
    khaoz_status status;
    khaoz_worldstore_token token;
    khaoz_tiles_product_outcome outcome;
    khaoz_tiles_refusal refusal;
};

inline prepared prepare(khaoz_worldstore_token lease, const khaoz_tiles_read_context& context) {
    prepared answer;
    dirty(answer.token, answer.outcome, answer.refusal);
    answer.status = with_hostile_fp([&] {
        return khaoz_tiles_prepare_clearance(lease, &context, &answer.token, &answer.outcome, &answer.refusal);
    });
    return answer;
}

/// Releases its plan on scope exit unless the test did.
class owned_plan {
  public:
    explicit owned_plan(const product_publication& world) {
        const auto answer = prepare(world.lease.token, world.context);
        REQUIRE(answer.status == KHAOZ_OK);
        CHECK((all_zero(answer.outcome) && all_zero(answer.refusal)));
        REQUIRE(answer.token != 0);
        token = answer.token;
    }
    ~owned_plan() {
        if (token != 0)
            khaoz_tiles_release_clearance_plan(token);
    }
    owned_plan(const owned_plan&) = delete;
    owned_plan& operator=(const owned_plan&) = delete;

    khaoz_status release() noexcept { return khaoz_tiles_release_clearance_plan(std::exchange(token, 0)); }

    khaoz_worldstore_token token{};
};

/// The units of a present text.
inline std::u16string units_at(std::span<const std::uint8_t> text, const khaoz_tiles_text_range& range) {
    REQUIRE((range.present == 1 && range.offset_bytes % 2 == 0 && range.length_bytes % 2 == 0));
    REQUIRE(std::size_t{range.offset_bytes} + range.length_bytes <= text.size());
    std::u16string units;
    for (std::size_t i = range.offset_bytes; units.size() * 2 < range.length_bytes; i += 2)
        units.push_back(static_cast<char16_t>(unsigned{text[i]} | (unsigned{text[i + 1]} << 8U)));
    return units;
}

/// A mesh reference and its products.
using demand = std::pair<std::u16string, std::uint8_t>;

struct schedule_room {
    std::uint32_t rows, text;
};

struct schedule_copy {
    khaoz_status status;
    std::vector<khaoz_tiles_clearance_input> rows;
    std::vector<std::uint8_t> text;
    khaoz_tiles_clearance_input_counts counts;
    khaoz_tiles_refusal refusal;

    [[nodiscard]] bool untouched() const {
        const auto kept = [](std::byte value) { return value == std::byte{canary}; };
        return std::ranges::all_of(std::as_bytes(std::span(rows)), kept) &&
               std::ranges::all_of(std::as_bytes(std::span(text)), kept);
    }
};

inline schedule_copy read_schedule(khaoz_worldstore_token plan, schedule_room room) {
    schedule_copy copy;
    copy.rows.resize(room.rows);
    copy.text.resize(room.text, static_cast<std::uint8_t>(canary));
    for (auto& row : copy.rows)
        dirty(row);
    dirty(copy.counts, copy.refusal);
    const khaoz_tiles_clearance_input_buffers buffers{copy.rows.data(), copy.text.data(), room.rows, room.text};
    copy.status =
        with_hostile_fp([&] { return khaoz_tiles_read_clearance_inputs(plan, &buffers, &copy.counts, &copy.refusal); });
    return copy;
}

/// Reads one plan with exactly the room that it asks for.
inline std::vector<demand> schedule_of(khaoz_worldstore_token plan) {
    const auto sized = read_schedule(plan, {0, 0});
    const schedule_room room{sized.counts.rows_required, sized.counts.text_required};
    const auto copy = read_schedule(plan, room);
    REQUIRE(copy.status == KHAOZ_OK);
    CHECK((copy.counts.rows_written == room.rows && copy.counts.text_written == room.text));
    CHECK(all_zero(copy.refusal));
    std::vector<demand> demands;
    std::uint32_t end = 0;
    for (const auto& row : copy.rows) {
        CHECK((row.ordinal == demands.size() && all_zero(row.reserved) && all_zero(row.mesh_ref.reserved)));
        CHECK((row.mesh_ref.present == 1 && row.mesh_ref.offset_bytes == end));
        end += row.mesh_ref.length_bytes;
        demands.emplace_back(units_at(copy.text, row.mesh_ref), row.demand);
    }
    CHECK(end == room.text);
    return demands;
}

} // namespace khaoz::test
