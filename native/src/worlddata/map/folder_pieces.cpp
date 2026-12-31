#include "folder_pieces.hpp"

#include "folder_cells.hpp"
#include "folder_page_rows.hpp"
#include "foliage.hpp"
#include "patch_limits.hpp"
#include "plant_chunk_axis.hpp"

#include "../common/base64.hpp"

#include <algorithm>
#include <cmath>
#include <optional>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr std::string_view no_text = R"("")";

/// What the rows of one list are sorted by: a number, then texts by their UTF-16 units.
struct row_key {
    std::int64_t number = 0;
    std::array<std::string_view, 3> texts{no_text, no_text, no_text};
};

int compare(const row_key& a, const row_key& b) {
    if (a.number != b.number)
        return a.number < b.number ? -1 : 1;
    for (std::size_t at = 0; at < a.texts.size(); ++at)
        if (const auto order = canonical_order(a.texts[at], b.texts[at]); order != 0)
            return order;
    return 0;
}

std::array<std::string_view, 3> reference_key(std::string_view reference) {
    const canonical_object object(reference);
    return {object.at("scope"), object.at("kind"), object.at("id")};
}

row_key key_of(thing_list list, const folder_cells& cells, const canonical_object& row) {
    const auto whole = [&](std::string_view name) {
        return cells.whole(row.at(name), 0, std::numeric_limits<std::int32_t>::max());
    };
    switch (list) {
    case thing_list::area:
        return {cells.whole(row.at("order"), std::numeric_limits<std::int64_t>::min(),
                            std::numeric_limits<std::int64_t>::max())};
    case thing_list::transfer: {
        const canonical_object child(canonical_object(row.at("binding")).at("child"));
        return {0, {row.at("instanceId"), child.at("kind"), child.at("key")}};
    }
    case thing_list::attachment:
        return {0, {row.at("placementId"), row.at("kind"), row.at("resourceId")}};
    case thing_list::transform:
        return {0, {row.at("kind"), row.at("ownerId"), no_text}};
    case thing_list::roof:
        return {0, {row.at("scope"), row.at("kind"), row.at("id")}};
    case thing_list::plant_owner:
        return {whole("layer"), reference_key(row.at("owner"))};
    case thing_list::plant_mask:
        return {whole("layer"), {row.at("id"), no_text, no_text}};
    default:
        return {0, {row.at("id"), no_text, no_text}};
    }
}

/// Collects the numbers of one row. A row whose form is wrong is refused before its numbers are used.
class number_reader {
  public:
    explicit number_reader(things_piece& piece) : piece_(piece) {}

    void read(thing_list list, const folder_cells& cells, std::string_view text, std::uint64_t line) {
        if (list == thing_list::placement) {
            const canonical_object row(text);
            if (const auto number = row.find("numericId"))
                add(cells, *number, {0, row.at("id"), line, false});
        } else if (list == thing_list::instance) {
            const canonical_object row(text);
            for (const auto entry : canonical_items(canonical_object(row.at("bindings")).at("entries")))
                add_binding(cells, entry, line, row.is_true("removed"));
        } else if (list == thing_list::transfer) {
            const canonical_object row(text);
            add_binding(cells, row.at("binding"), line, building_removed(row.at("instanceId")));
        }
    }

  private:
    /// A building that is not in this square has no transfers here either, so its numbers are only kept. The rows of
    /// buildings and transfers have the same order, so each building is read once, however many transfers it has.
    [[nodiscard]] bool building_removed(std::string_view id) {
        const auto buildings = piece_.of(thing_list::instance);
        for (; next_ < buildings.size(); ++next_, building_ = {}) {
            if (building_.empty()) {
                const canonical_object row(buildings[next_]);
                building_ = row.at("id");
                removed_ = row.is_true("removed");
            }
            if (const auto order = canonical_order(building_, id); order >= 0)
                return order != 0 || removed_;
        }
        return true;
    }

    void add_binding(const folder_cells& cells, std::string_view text, std::uint64_t line, bool removed) {
        const canonical_object binding(text);
        const auto number = binding.at("numericId");
        if (number != "null")
            add(cells, number, {0, binding.at("worldId"), line, removed || binding.is_true("removed")});
    }

    void add(const folder_cells& cells, std::string_view text, held_number held) {
        const auto number = canonical_int64(canonical_inside(cells.text(text)));
        cells.require(number.has_value());
        held.number = number.value_or(0);
        piece_.numbers.push_back(held);
    }

    things_piece& piece_;
    /// The first building that does not stand before the last transfer, and its name once it has been read.
    std::size_t next_ = 0;
    std::string_view building_;
    bool removed_ = false;
};

/// How often a text stands in another one, which bounds the numbers that a piece can hold.
std::uint64_t count_of(std::string_view text, std::string_view part) {
    std::uint64_t count = 0;
    for (auto at = text.find(part); at != std::string_view::npos; at = text.find(part, at + part.size()))
        ++count;
    return count;
}

/// The one member of a row, whose name says what it is.
canonical_member only_member(const folder_cells& cells, std::string_view row) {
    cells.require(row.starts_with('{'));
    const canonical_object object(row);
    cells.require(object.members().size() == 1);
    return object.members().front();
}

std::int64_t slot_of(const folder_cells& cells, std::string_view quoted) {
    const auto slot = canonical_int64(canonical_inside(cells.text(quoted)));
    cells.require(slot.has_value());
    return slot.value_or(0);
}

} // namespace

std::uint64_t things_piece::retained_bytes() const noexcept {
    return file.bytes.capacity() + bytes_of(rows) + bytes_of(numbers);
}
std::uint64_t ground_piece::retained_bytes() const noexcept { return file.bytes.capacity() + bytes_of(patches); }
std::uint64_t plants_piece::retained_bytes() const noexcept { return file.bytes.capacity() + bytes_of(chunks); }

square_place square_of_chunk(const settings_layer& layer, const plant_row& chunk) noexcept {
    foliage::layer raster{};
    raster.origin_x = layer.origin_x;
    raster.origin_z = layer.origin_z;
    raster.cell_size = layer.cell_size;
    const auto square_at = [&](plant_axis axis, std::int32_t number) {
        const auto squares = std::floor(plant_chunk_axis(raster, axis).edge(number) / float{square_metres});
        return static_cast<std::int32_t>(std::clamp(squares, -32769.0F, 32768.0F));
    };
    return {square_at(plant_axis::x, chunk.x), square_at(plant_axis::z, chunk.z)};
}

things_piece read_things_piece(folder_bytes file, square_place square, std::string_view map_id, const row_form& form,
                               folder_budget& budget) {
    things_piece piece{};
    piece.file = std::move(file);
    const auto text = piece.file.text();
    const folder_lines lines(text, {folder_kind::things, square}, map_id);
    piece.mark = lines.mark();
    make_room(piece.rows, lines.count(), lines, budget);
    make_room(piece.numbers, count_of(text, R"("numericId":")"), lines, budget);

    std::size_t list = 0;
    std::optional<row_key> last;
    lines.for_each([&](std::string_view row, std::uint64_t line) {
        const folder_cells cells(lines, line);
        const auto [name, value] = only_member(cells, row);
        const auto next =
            static_cast<std::size_t>(std::ranges::find(thing_list_names, name) - thing_list_names.begin());
        cells.require(next < thing_list_names.size() && next >= list && value.starts_with('{'));
        if (next != list)
            last.reset();
        for (; list < next; ++list)
            piece.starts[list + 1] = static_cast<std::uint32_t>(piece.rows.size());
        const auto kind = static_cast<thing_list>(list);
        cells.require(kind != thing_list::water || value.size() <= max_water_row_bytes, folder_fault::over_limit);
        const auto key = key_of(kind, cells, canonical_object(value));
        cells.require(!last || compare(*last, key) < 0);
        last = key;
        piece.rows.push_back(value);
    });
    for (; list < thing_list_names.size(); ++list)
        piece.starts[list + 1] = static_cast<std::uint32_t>(piece.rows.size());

    // A row stands on every second line behind the head.
    const auto line_of = [](std::size_t row) { return std::uint64_t{3} + 2 * std::uint64_t{row}; };
    number_reader numbers(piece);
    for (std::size_t at = 0; at < thing_list_names.size(); ++at) {
        const auto kind = static_cast<thing_list>(at);
        const auto rows = piece.of(kind);
        if (const auto wrong = form.first_wrong(kind, rows, budget))
            lines.refuse(folder_fault::malformed, line_of(piece.starts[at] + *wrong));
        for (std::size_t row = 0; row < rows.size(); ++row) {
            const auto line = line_of(piece.starts[at] + row);
            numbers.read(kind, folder_cells(lines, line), rows[row], line);
        }
    }
    return piece;
}

ground_piece read_ground_piece(folder_bytes file, square_place square, std::string_view map_id, folder_budget& budget) {
    ground_piece piece{std::move(file), {}};
    const folder_lines lines(piece.file.text(), {folder_kind::ground, square}, map_id);
    make_room(piece.patches, lines.count(), lines, budget);
    struct patch_key {
        std::string_view surface;
        std::int64_t z;
        std::int64_t x;
    };
    std::optional<patch_key> last;
    lines.for_each([&](std::string_view row, std::uint64_t line) {
        const folder_cells cells(lines, line);
        const auto [name, value] = only_member(cells, row);
        cells.require(name == "patch" && value.starts_with('{'));
        cells.require(value.size() <= max_patch_encoded_bytes, folder_fault::over_limit);
        const canonical_object key(canonical_object(value).at("key"));
        const patch_key now{cells.text(key.at("surfaceId")), slot_of(cells, key.at("slotZ")),
                            slot_of(cells, key.at("slotX"))};
        if (last) {
            const auto order = canonical_order(last->surface, now.surface);
            cells.require(order < 0 || (order == 0 && std::pair(last->z, last->x) < std::pair(now.z, now.x)));
        }
        last = now;
        cells.require(row_form::patch(value, budget));
        piece.patches.push_back(value);
    });
    return piece;
}

plants_piece read_plants_piece(folder_bytes file, square_place region, std::string_view map_id,
                               const settings_layer& layer, folder_budget& budget) {
    plants_piece piece{std::move(file), {}};
    const folder_lines lines(piece.file.text(), {folder_kind::plants, region, layer.number}, map_id);
    if (lines.layer_id() != layer.id)
        lines.refuse(folder_fault::other_owner, 1);
    make_room(piece.chunks, lines.count(), lines, budget);
    std::vector<std::byte> density;
    lines.for_each([&](std::string_view row, std::uint64_t line) {
        const folder_cells cells(lines, line);
        const auto [member, value] = only_member(cells, row);
        cells.require(member == "chunk");
        folder_members members(cells, value);
        const auto x = members.need("x"), z = members.need("z"), text = members.need("density");
        members.done();
        constexpr auto most = foliage::max_extent / foliage::chunk_size;
        plant_row chunk{static_cast<std::int32_t>(cells.whole(x, -most, most)),
                        static_cast<std::int32_t>(cells.whole(z, -most, most)),
                        canonical_inside(cells.text(text)),
                        {}};
        cells.require(chunk.density.size() == foliage::max_density_token_chars &&
                      decode_base64(chunk.density, density, base64_mode::json_byte_array) &&
                      density.size() == foliage::density_bytes);
        cells.require(piece.chunks.empty() ||
                      std::pair(piece.chunks.back().z, piece.chunks.back().x) < std::pair(chunk.z, chunk.x));
        chunk.sha256 = sha256(density);
        piece.chunks.push_back(chunk);
    });
    return piece;
}

} // namespace khaoz::worlddata::map
