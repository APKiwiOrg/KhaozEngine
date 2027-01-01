#include "reach_rows.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <stdexcept>
#include <string_view>
#include <type_traits>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

std::size_t slot_of(square_place region, square_place square) noexcept {
    const auto x = square.x - region.x * region_squares;
    const auto z = square.z - region.z * region_squares;
    return static_cast<std::size_t>(z) * region_squares + static_cast<std::size_t>(x);
}

square_place square_at(square_place region, std::size_t slot) noexcept {
    const auto x = static_cast<std::int32_t>(slot % region_squares);
    const auto z = static_cast<std::int32_t>(slot / region_squares);
    return {region.x * region_squares + x, region.z * region_squares + z};
}

template <typename Row, typename Visit> void visit_text(Row& row, const Visit& visit) {
    if constexpr (std::is_same_v<std::remove_const_t<Row>, back_entry>) {
        visit(row.target_id);
        visit(row.source_id);
    } else {
        visit(row.id);
        if constexpr (std::is_same_v<std::remove_const_t<Row>, reach_entry>)
            visit(row.anchor);
        if constexpr (std::is_same_v<std::remove_const_t<Row>, plant_entry>)
            if (row.mask_id)
                visit(*row.mask_id);
    }
}

struct row_sizes {
    std::size_t things = 0;
    std::size_t names = 0;
    std::size_t plants = 0;
    std::size_t backs = 0;
    std::size_t text = 0;

    template <typename Row> void measure(std::span<const Row> rows, std::size_t& count) {
        count += rows.size();
        for (const auto& row : rows)
            visit_text(row, [&](std::string_view word) { text += word.size(); });
    }

    void measure(const reached_square_rows& rows) {
        measure(rows.things, things);
        measure(rows.names, names);
        measure(rows.plants, plants);
        measure(rows.backs, backs);
    }

    [[nodiscard]] std::uint64_t bytes() const noexcept {
        return things * sizeof(reach_entry) + names * sizeof(name_entry) + plants * sizeof(plant_entry) +
               backs * sizeof(back_entry) + text;
    }
};

template <typename Row> void copy_rows(std::vector<Row>& target, std::span<const Row> source, std::span<char>& text) {
    for (auto row : source) {
        visit_text(row, [&](std::string_view& word) {
            if (word.empty()) {
                word = {};
                return;
            }
            const auto own = text.first(word.size());
            std::ranges::copy(word, own.begin());
            word = {own.data(), own.size()};
            text = text.subspan(own.size());
        });
        target.push_back(row);
    }
}

template <typename Row> std::span<const Row> rows_at(const std::vector<Row>& rows, square_place square) noexcept {
    const auto found = std::ranges::equal_range(
        rows, square, [](square_place a, square_place b) { return place_order(a, b) < 0; }, &Row::square);
    return {found.begin(), found.end()};
}

} // namespace

held_piece<retained_reach_rows>
retained_reach_rows::keep(held_piece<reach_page>& page, std::span<const square_place> squares, folder_budget& budget) {
    if (squares.empty()) {
        page = {};
        return {};
    }
    const auto region = region_of(squares.front());
    std::bitset<slots> met;
    for (const auto square : squares) {
        if (region_of(square) != region)
            throw std::invalid_argument("Reach rows must come from one region");
        met.set(slot_of(region, square));
    }

    std::array<reached_square_rows, slots> picked;
    row_sizes sizes;
    if (page) {
        for (std::size_t slot = 0; slot < slots; ++slot) {
            if (!met[slot])
                continue;
            const auto square = square_at(region, slot);
            auto& rows = picked[slot];
            rows = {page->things_of(square), page->names_of(square), page->plants_of(square), page->backs_of(square)};
            sizes.measure(rows);
        }
    }

    constexpr auto owner_bytes = sizeof(retained_reach_rows) + 3 * sizeof(void*);
    auto kept = held_piece<retained_reach_rows>::make_owned(owner_bytes + sizes.bytes(), budget, [&] {
        retained_reach_rows rows;
        rows.region_ = region;
        rows.met_ = met;
        if (sizes.text != 0)
            rows.text_ = std::make_unique_for_overwrite<char[]>(sizes.text);
        rows.things_.reserve(sizes.things);
        rows.names_.reserve(sizes.names);
        rows.plants_.reserve(sizes.plants);
        rows.backs_.reserve(sizes.backs);
        std::span<char> text(rows.text_.get(), sizes.text);
        for (const auto& source : picked) {
            copy_rows(rows.things_, source.things, text);
            copy_rows(rows.names_, source.names, text);
            copy_rows(rows.plants_, source.plants, text);
            copy_rows(rows.backs_, source.backs, text);
        }
        return std::make_shared<const retained_reach_rows>(std::move(rows));
    });
    page = {};
    return kept;
}

std::optional<reached_square_rows> retained_reach_rows::at(square_place square) const noexcept {
    if (region_of(square) != region_ || !met_[slot_of(region_, square)])
        return std::nullopt;
    return reached_square_rows{rows_at(things_, square), rows_at(names_, square), rows_at(plants_, square),
                               rows_at(backs_, square)};
}

} // namespace khaoz::worlddata::map
