#include "folder_pages.hpp"

#include "folder_cells.hpp"
#include "folder_digests.hpp"
#include "folder_numbers.hpp"
#include "folder_page_rows.hpp"
#include "folder_reach_forms.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <limits>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

/// Counts the rows that start like this. A row of another kind is refused later, when it is read.
std::uint64_t rows_like(std::string_view text, std::string_view start) {
    std::uint64_t count = 0;
    for (auto at = text.find('\n'); at != std::string_view::npos; at = text.find('\n', at + 1))
        count += text.substr(at + 1).starts_with(start);
    return count;
}

region_entry read_region_entry(const folder_cells& cells, std::string_view value) {
    folder_members members(cells, value);
    region_entry entry{};
    const auto x = members.need("x"), z = members.need("z");
    entry.place = place_of(cells, x, z);
    cells.require(region_in_range(entry.place), folder_fault::out_of_range);
    if (const auto digest = members.maybe("digest"))
        entry.digest = cells.hash<32>(*digest);
    if (const auto file = members.maybe("region"))
        entry.region = cells.file(*file, {folder_kind::region, entry.place});
    if (const auto file = members.maybe("reach"))
        entry.reach = cells.file(*file, {folder_kind::reach, entry.place});
    if (const auto file = members.maybe("places"))
        entry.places = cells.file(*file, {folder_kind::places, entry.place});
    if (const auto file = members.maybe("numbers"))
        entry.numbers = cells.file(*file, {folder_kind::region_numbers, entry.place});
    members.done();
    cells.require(entry.region || entry.reach || entry.places || entry.numbers);
    return entry;
}

/// The file of a plant layer in this region, or of a numbered page.
numbered_file read_numbered(const folder_cells& cells, std::string_view value, folder_file name) {
    const bool plants = name.kind == folder_kind::plants;
    folder_members members(cells, value);
    const auto n = members.need(plants ? "layer" : "n"), file = members.need("file");
    members.done();
    const auto last_page =
        name.kind == folder_kind::numbers ? last_number_page : std::numeric_limits<std::int32_t>::max();
    name.n = cells.whole(n, plants ? 1 : 0, plants ? 65535 : last_page);
    return {name.n, cells.file(file, name)};
}

void add_numbered(const folder_cells& cells, std::vector<numbered_file>& rows, const numbered_file& row) {
    cells.require(rows.empty() || rows.back().n < row.n);
    rows.push_back(row);
}

square_entry read_square_entry(const folder_cells& cells, std::string_view value) {
    folder_members members(cells, value);
    square_entry entry{};
    const auto x = members.need("x"), z = members.need("z");
    entry.place = place_of(cells, x, z);
    if (const auto file = members.maybe("things"))
        entry.things = cells.file(*file, {folder_kind::things, entry.place});
    if (const auto file = members.maybe("ground"))
        entry.ground = cells.file(*file, {folder_kind::ground, entry.place});
    if (const auto digests = members.maybe("digests")) {
        folder_members kinds(cells, *digests);
        bool any = false;
        for (std::size_t kind = 0; kind < entry.digests.size(); ++kind)
            if (const auto digest = kinds.maybe(square_kind_names[kind])) {
                entry.digests[kind] = cells.hash<16>(*digest);
                any = true;
            }
        kinds.done();
        cells.require(any);
    }
    if (const auto reach = members.maybe("reach"))
        entry.reach = cells.hash<16>(*reach);
    members.done();
    return entry;
}

void check_anchor(const folder_cells& cells, std::string_view anchor) {
    const auto parts = cells.list<3>(anchor);
    static_cast<void>(cells.text(parts[0]));
    for (const auto slot : {parts[1], parts[2]})
        cells.require(canonical_int64(canonical_inside(cells.text(slot))).has_value());
}

reach_entry read_reach_entry(const folder_cells& cells, std::string_view value) {
    constexpr std::string_view mark = "\"turned\"";
    const bool turned = value.ends_with(std::string(",").append(mark).append("]"));
    std::array<std::string_view, 14> row{};
    if (turned)
        row = cells.list<14>(value);
    else
        std::ranges::copy(cells.list<13>(value), row.begin());
    reach_entry entry{};
    entry.turned = turned;
    entry.square = place_of(cells, row[1], row[2]);
    entry.owner = place_of(cells, row[6], row[7]);
    cells.require(row[0] == "\"in\"");
    entry.patch = row[3] == "\"patch\"";
    entry.kind = entry.patch ? thing_kind::surface : kind_of(cells, row[3]);
    entry.id = cells.text(row[4]);
    entry.anchor = row[5];
    const bool anchored = entry.patch || entry.kind == thing_kind::record;
    if (anchored)
        check_anchor(cells, entry.anchor);
    else
        cells.require(entry.anchor == "null");
    cells.require(anchored || entry.kind == thing_kind::instance || entry.kind == thing_kind::light ||
                  entry.kind == thing_kind::placement || entry.kind == thing_kind::water);
    for (std::size_t at = 0; at < entry.box.size(); ++at)
        entry.box[at] = cells.whole(row[8 + at], std::numeric_limits<std::int64_t>::min(),
                                    std::numeric_limits<std::int64_t>::max());
    const bool can_paint = entry.patch || entry.kind == thing_kind::instance || entry.kind == thing_kind::placement;
    cells.require(entry.box[0] <= entry.box[2] && entry.box[1] <= entry.box[3] && (!turned || can_paint) &&
                  (turned || entry.owner != entry.square));
    entry.digest = cells.hash<16>(row[12]);
    return entry;
}

/// Whether the box in the row touches the square of the row.
bool touches_square(const reach_entry& entry) noexcept {
    constexpr std::int64_t side = std::int64_t{square_metres} * 100;
    const auto touches = [](std::int32_t square, std::int64_t low, std::int64_t high) {
        return low <= (std::int64_t{square} + 1) * side && high >= std::int64_t{square} * side;
    };
    return touches(entry.square.x, entry.box[0], entry.box[2]) && touches(entry.square.z, entry.box[1], entry.box[3]);
}

template <typename Row> const Row* at_place(const std::vector<Row>& rows, square_place place) noexcept {
    const auto found = std::ranges::lower_bound(
        rows, place, [](square_place a, square_place b) { return place_order(a, b) < 0; }, &Row::place);
    return found != rows.end() && found->place == place ? &*found : nullptr;
}

template <typename Row> std::span<const Row> of_square(const std::vector<Row>& rows, square_place place) noexcept {
    const auto found = std::ranges::equal_range(
        rows, place, [](square_place a, square_place b) { return place_order(a, b) < 0; }, &Row::square);
    return {found.begin(), found.end()};
}

std::string_view page_kind(const reach_entry& entry) noexcept {
    return entry.patch ? "patch" : thing_kind_names[static_cast<std::size_t>(entry.kind)];
}

} // namespace

bool page_before(const reach_entry& a, const reach_entry& b) {
    if (a.square != b.square)
        return place_order(a.square, b.square) < 0;
    if (const auto order = page_kind(a).compare(page_kind(b)); order != 0)
        return order < 0;
    if (const auto order = canonical_order(a.id, b.id); order != 0)
        return order < 0;
    if (const auto order = a.anchor.compare(b.anchor); order != 0)
        return order < 0;
    return place_order(a.owner, b.owner) < 0;
}

bool page_before(const name_entry& a, const name_entry& b) {
    if (a.square != b.square)
        return place_order(a.square, b.square) < 0;
    return a.kind != b.kind ? a.kind < b.kind : canonical_order(a.id, b.id) < 0;
}

const region_entry* start_page::region(square_place place) const noexcept { return at_place(regions, place); }
const square_entry* region_page::square(square_place place) const noexcept { return at_place(squares, place); }
std::span<const reach_entry> reach_page::things_of(square_place square) const noexcept {
    return of_square(things, square);
}
std::span<const name_entry> reach_page::names_of(square_place square) const noexcept {
    return of_square(names, square);
}

std::span<const plant_entry> reach_page::plants_of(square_place square) const noexcept {
    return of_square(plants, square);
}
std::span<const back_entry> reach_page::backs_of(square_place square) const noexcept {
    return of_square(backs, square);
}

std::uint64_t start_page::retained_bytes() const noexcept {
    return map_id.size() + 1 + bytes_of(regions) + bytes_of(ids) + bytes_of(numbers);
}
std::uint64_t region_page::retained_bytes() const noexcept { return bytes_of(squares) + bytes_of(plants); }
std::uint64_t reach_page::retained_bytes() const noexcept {
    return file.bytes.capacity() + bytes_of(things) + bytes_of(names) + bytes_of(plants) + bytes_of(backs);
}
std::uint64_t models_page::retained_bytes() const noexcept { return file.bytes.capacity() + bytes_of(models); }

start_page read_start_page(const folder_bytes& file, folder_budget& budget) {
    const folder_file name{folder_kind::world};
    const auto text = file.text();
    // The start page is the one that names the map, so its own head says which id every other file must have.
    const auto head = text.substr(0, text.find('\n'));
    if (!canonical_json(head) || !head.starts_with('{'))
        throw folder_refused({folder_fault::malformed, name});
    canonical_walk members(head);
    const auto version = members.maybe("formatVersion");
    if (!version)
        throw folder_refused({folder_fault::malformed, name});
    if (*version != "10")
        throw folder_refused({folder_fault::other_version, name});
    const auto map_id = members.maybe("map");
    if (!map_id || !map_id->starts_with('"'))
        throw folder_refused({folder_fault::malformed, name});
    if (!budget.charge(map_id->size() + 1))
        throw folder_refused({folder_fault::over_budget, name});
    start_page page{};
    page.map_id = *map_id;
    const folder_lines lines(text, name, page.map_id);
    make_room(page.regions, rows_like(text, "{\"region\":"), lines, budget);
    make_room(page.ids, rows_like(text, "{\"ids\":"), lines, budget);
    make_room(page.numbers, rows_like(text, "{\"numbers\":"), lines, budget);

    // The place of each kind of row in the one order of the page.
    enum class part : std::uint8_t { start, settings, models, buckets, regions, ids, numbers };
    auto last = part::start;
    lines.for_each([&](std::string_view row, std::uint64_t line) {
        const folder_cells cells(lines, line);
        folder_members members(cells, row);
        const auto enter = [&](part next, bool often) {
            cells.require(often ? last <= next : last < next);
            last = next;
        };
        if (const auto settings = members.maybe("settings")) {
            enter(part::settings, false);
            page.settings = cells.file(*settings, {folder_kind::settings});
        } else if (const auto models = members.maybe("models")) {
            enter(part::models, false);
            page.models = cells.file(*models, {folder_kind::models});
        } else if (const auto buckets = members.maybe("idBuckets")) {
            enter(part::buckets, false);
            page.id_buckets =
                static_cast<std::int32_t>(cells.whole(*buckets, 1, std::numeric_limits<std::int32_t>::max()));
            cells.require(std::has_single_bit(static_cast<std::uint32_t>(page.id_buckets)));
        } else if (const auto region = members.maybe("region")) {
            enter(part::regions, true);
            const auto entry = read_region_entry(cells, *region);
            cells.require(page.regions.empty() || place_order(page.regions.back().place, entry.place) < 0);
            page.regions.push_back(entry);
        } else if (const auto ids = members.maybe("ids")) {
            enter(part::ids, true);
            add_numbered(cells, page.ids, read_numbered(cells, *ids, {folder_kind::ids}));
            cells.require(page.ids.back().n < page.id_buckets, folder_fault::out_of_range);
        } else {
            const auto numbers = members.need("numbers");
            enter(part::numbers, true);
            add_numbered(cells, page.numbers, read_numbered(cells, numbers, {folder_kind::numbers}));
        }
        members.done();
    });
    if (page.settings.bytes == 0 || page.id_buckets == 0)
        lines.refuse(folder_fault::malformed, 1);
    page.revision = {sha256(file.bytes), file.bytes.size()};
    return page;
}

region_page read_region_page(const folder_bytes& file, square_place region, std::string_view map_id,
                             folder_budget& budget) {
    const auto text = file.text();
    const folder_lines lines(text, {folder_kind::region, region}, map_id);
    region_page page;
    make_room(page.squares, rows_like(text, "{\"square\":"), lines, budget);
    make_room(page.plants, rows_like(text, "{\"plants\":"), lines, budget);
    lines.for_each([&](std::string_view row, std::uint64_t line) {
        const folder_cells cells(lines, line);
        folder_members members(cells, row);
        if (const auto square = members.maybe("square")) {
            const auto entry = read_square_entry(cells, *square);
            cells.require(region_of(entry.place) == region, folder_fault::other_owner);
            cells.require(page.plants.empty() &&
                          (page.squares.empty() || place_order(page.squares.back().place, entry.place) < 0));
            page.squares.push_back(entry);
        } else {
            add_numbered(cells, page.plants,
                         read_numbered(cells, members.need("plants"), {folder_kind::plants, region}));
        }
        members.done();
    });
    return page;
}

reach_page read_reach_page(folder_bytes file, square_place region, std::string_view map_id, folder_budget& budget) {
    // The rows keep views of these bytes, whose storage moves with the vector.
    reach_page page{std::move(file), {}, {}, {}, {}};
    const auto text = page.file.text();
    const folder_lines lines(text, {folder_kind::reach, region}, map_id);
    make_room(page.things, rows_like(text, "[\"in\","), lines, budget);
    make_room(page.names, rows_like(text, "[\"ref\","), lines, budget);
    make_room(page.plants, rows_like(text, "[\"plant\","), lines, budget);
    make_room(page.backs, rows_like(text, "[\"back\","), lines, budget);
    enum class row_kind : std::uint8_t { in, ref, plant, back };
    std::optional<square_place> previous;
    row_kind previous_kind{};
    const fp::FpScope scope;
    lines.for_each([&](std::string_view row, std::uint64_t line) {
        const folder_cells cells(lines, line);
        const auto add = [&]<typename Entry>(std::vector<Entry>& rows, Entry entry, row_kind kind) {
            if (previous) {
                const auto order = place_order(*previous, entry.square);
                cells.require(order < 0 || (order == 0 && previous_kind <= kind));
            }
            cells.require(rows.empty() || page_before(rows.back(), entry));
            cells.require(region_of(entry.square) == region, folder_fault::other_owner);
            previous = entry.square;
            previous_kind = kind;
            rows.push_back(entry);
        };
        if (row.starts_with("[\"ref\",")) {
            const auto values = cells.list<7>(row);
            const name_entry entry{place_of(cells, values[1], values[2]), place_of(cells, values[5], values[6]),
                                   cells.text(values[4]), kind_of(cells, values[3])};
            cells.require(entry.owner != entry.square);
            add(page.names, entry, row_kind::ref);
        } else if (row.starts_with("[\"plant\",")) {
            add(page.plants, read_plant_reach(scope, cells, row, budget), row_kind::plant);
        } else if (row.starts_with("[\"back\",")) {
            add(page.backs, read_back_reach(cells, row), row_kind::back);
        } else {
            add(page.things, read_reach_entry(cells, row), row_kind::in);
            cells.require(touches_square(page.things.back()));
        }
    });
    return page;
}

models_page read_models_page(folder_bytes file, std::string_view map_id, folder_budget& budget) {
    models_page page{std::move(file), {}};
    const auto text = page.file.text();
    const folder_lines lines(text, {folder_kind::models}, map_id);
    make_room(page.models, lines.count(), lines, budget);
    lines.for_each([&](std::string_view row, std::uint64_t line) {
        const folder_cells cells(lines, line);
        const auto values = cells.list<4>(row);
        const bool prefab = values[0] == "\"prefab\"";
        cells.require(prefab || values[0] == "\"asset\"");
        const model_entry entry{cells.text(values[1]), cells.hash<16>(values[2]), cells.hash<16>(values[3]), prefab};
        const auto* last = page.models.empty() ? nullptr : &page.models.back();
        cells.require(last == nullptr ||
                      (last->prefab == prefab ? canonical_order(last->id, entry.id) < 0 : !last->prefab && prefab));
        page.models.push_back(entry);
    });
    return page;
}

} // namespace khaoz::worlddata::map
