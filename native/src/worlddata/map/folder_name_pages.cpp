#include "folder_name_pages.hpp"

#include "folder_cells.hpp"
#include "folder_numbers.hpp"
#include "folder_page_rows.hpp"

#include "../common/sha256.hpp"
#include "../json/json_reader.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <cstddef>
#include <ranges>
#include <span>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

template <typename Number>
double read_number(const fp::FpScope& scope, const folder_cells& cells, std::string_view text) {
    Number value{};
    cells.require(json::parse_number(scope, text, value) == json::number_status::parsed);
    return value;
}

/// The position of a place. The file writes a spawn in binary32 and everything else in binary64.
std::optional<place_entry::point> read_point(const folder_cells& cells, place_kind kind,
                                             std::span<const std::string_view, 3> text) {
    if (kind == place_kind::area) {
        cells.require(std::ranges::all_of(text, [](std::string_view part) { return part == "null"; }));
        return std::nullopt;
    }
    const fp::FpScope scope;
    if (kind == place_kind::marker)
        return place_entry::point{read_number<double>(scope, cells, text[0]),
                                  read_number<double>(scope, cells, text[1]),
                                  read_number<double>(scope, cells, text[2])};
    cells.require(text[1] == "null");
    return place_entry::point{read_number<float>(scope, cells, text[0]), std::nullopt,
                              read_number<float>(scope, cells, text[2])};
}

place_entry read_place(const folder_cells& cells, std::string_view row) {
    const auto values = cells.list<11>(row);
    const auto kind = std::ranges::find(place_kind_names, canonical_inside(cells.text(values[0])));
    cells.require(kind != place_kind_names.end());
    place_entry entry{};
    entry.kind = static_cast<place_kind>(kind - place_kind_names.begin());
    entry.id = cells.text(values[1]);
    entry.name = cells.text(values[2]);
    entry.role = cells.text(values[3]);
    if (values[4] != "null")
        entry.archetype = cells.text(values[4]);
    cells.require(values[5] == "true" || values[5] == "false");
    entry.enabled = values[5] == "true";
    entry.at = read_point(cells, entry.kind, std::span(values).subspan<6, 3>());
    entry.square = place_of(cells, values[9], values[10]);

    constexpr std::string_view nothing = R"("")";
    const bool area = entry.kind == place_kind::area, marker = entry.kind == place_kind::marker;
    cells.require((entry.id == nothing) == area && (marker || entry.role == nothing));
    cells.require(marker || area || entry.name == nothing);
    cells.require(marker || entry.archetype.has_value() == (entry.kind == place_kind::spawn));
    cells.require(!area || entry.enabled);
    return entry;
}

/// Whether a row ends with the word for a name or a number that nothing alive has.
template <std::size_t Size>
std::pair<std::array<std::string_view, Size>, bool> read_home(const folder_cells& cells, std::string_view row) {
    const bool kept = row.ends_with(R"(,"kept"])");
    if (!kept)
        return {cells.list<Size>(row), false};
    std::array<std::string_view, Size> home{};
    const auto all = cells.list<Size + 1>(row);
    std::copy_n(all.begin(), Size, home.begin());
    return {home, true};
}

/// Whether this file is the one for a number.
bool stands_on(const folder_file& name, std::int64_t number) noexcept {
    const auto given = given_by(number);
    if (name.kind == folder_kind::region_numbers)
        return given && region_of(given->square) == name.place;
    return !given && number >= 1 && number < first_square_number && number / page_numbers == name.n;
}

/// The first four bytes of a hash say which page it is.
std::int32_t bucket_of(const digest256& digest, std::int32_t buckets) {
    std::uint32_t first = 0;
    for (const auto unit : std::span(digest).first<sizeof(first)>())
        first = first << 8U | std::to_integer<std::uint32_t>(unit);
    return static_cast<std::int32_t>(first % static_cast<std::uint32_t>(buckets));
}

} // namespace

bool page_before(const place_entry& a, const place_entry& b) {
    if (a.square != b.square)
        return place_order(a.square, b.square) < 0;
    if (a.kind != b.kind)
        return a.kind < b.kind;
    const auto order = canonical_order(a.id, b.id);
    return order != 0 ? order < 0 : canonical_order(a.name, b.name) < 0;
}

std::uint64_t places_page::retained_bytes() const noexcept { return file.bytes.capacity() + bytes_of(places); }
std::uint64_t ids_page::retained_bytes() const noexcept { return file.bytes.capacity() + bytes_of(ids); }
std::uint64_t numbers_page::retained_bytes() const noexcept { return file.bytes.capacity() + bytes_of(numbers); }

const number_entry* numbers_page::find(std::int64_t number) const noexcept {
    const auto found = std::ranges::lower_bound(numbers, number, {}, &number_entry::number);
    return found != numbers.end() && found->number == number ? &*found : nullptr;
}

places_page read_places_page(folder_bytes file, square_place region, std::string_view map_id, folder_budget& budget) {
    places_page page{std::move(file), {}};
    const folder_lines lines(page.file.text(), {folder_kind::places, region}, map_id);
    make_room(page.places, lines.count(), lines, budget);
    lines.for_each([&](std::string_view row, std::uint64_t line) {
        const folder_cells cells(lines, line);
        const auto entry = read_place(cells, row);
        cells.require(region_of(entry.square) == region, folder_fault::other_owner);
        cells.require(page.places.empty() || page_before(page.places.back(), entry));
        page.places.push_back(entry);
    });
    return page;
}

ids_page read_ids_page(folder_bytes file, std::int64_t n, std::string_view map_id, folder_budget& budget) {
    ids_page page{std::move(file), {}};
    const folder_lines lines(page.file.text(), {folder_kind::ids, {}, n}, map_id);
    make_room(page.ids, lines.count(), lines, budget);
    lines.for_each([&](std::string_view row, std::uint64_t line) {
        const folder_cells cells(lines, line);
        const auto [home, kept] = read_home<4>(cells, row);
        const id_entry entry{cells.text(home[0]), place_of(cells, home[2], home[3]), kind_of(cells, home[1]), kept};
        if (!page.ids.empty()) {
            const auto& last = page.ids.back();
            const auto order = canonical_order(last.id, entry.id);
            cells.require(order < 0 || (order == 0 && last.kind < entry.kind));
        }
        page.ids.push_back(entry);
    });
    return page;
}

numbers_page read_numbers_page(folder_bytes file, const folder_file& name, std::string_view map_id,
                               folder_budget& budget) {
    numbers_page page{std::move(file), {}};
    const folder_lines lines(page.file.text(), name, map_id);
    make_room(page.numbers, lines.count(), lines, budget);
    lines.for_each([&](std::string_view row, std::uint64_t line) {
        const folder_cells cells(lines, line);
        const auto [home, kept] = read_home<5>(cells, row);
        const auto number = canonical_int64(canonical_inside(cells.text(home[0])));
        cells.require(number.has_value());
        const number_entry entry{number.value_or(0), cells.text(home[2]), place_of(cells, home[3], home[4]),
                                 kind_of(cells, home[1]), kept};
        cells.require(stands_on(name, entry.number), folder_fault::other_owner);
        cells.require(page.numbers.empty() || page.numbers.back().number < entry.number);
        page.numbers.push_back(entry);
    });
    return page;
}

std::int32_t id_bucket_of(std::string_view group, std::int32_t buckets) {
    return bucket_of(sha256(std::as_bytes(std::span(group))), buckets);
}

std::vector<std::int32_t> id_buckets_of(std::string_view name, std::int32_t buckets) {
    std::vector<std::int32_t> all;
    sha256_stream hash;
    // Every part of the name that ends before a slash, and the whole name at last.
    for (std::size_t start = 0, next = 0;;) {
        const auto end = name.find('/', next);
        hash.append(std::as_bytes(std::span(name.substr(start, end == std::string_view::npos ? end : end - start))));
        all.push_back(bucket_of(hash.digest(), buckets));
        if (end == std::string_view::npos)
            break;
        start = end;
        next = end + 1;
    }
    std::vector<std::int32_t> found;
    for (const auto bucket : all | std::views::reverse)
        if (std::ranges::find(found, bucket) == found.end())
            found.push_back(bucket);
    return found;
}

} // namespace khaoz::worlddata::map
