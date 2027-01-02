#pragma once

#include "map_loose_pieces.hpp"

#include "worlddata/common/base64.hpp"
#include "worlddata/map/folder_page_set.hpp"
#include "worlddata/map/folder_squares.hpp"
#include "worlddata/map/folder_writing.hpp"

#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <memory>
#include <optional>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map::test_folder {

/// A rectangle of level cells in a slot.
struct level_cells {
    std::size_t min_z;
    std::size_t depth;
    /// A cell without ground, counted over the rows of the strip.
    std::optional<std::size_t> hole{};
};

inline std::string patch_key(std::string_view floor, std::int32_t x, std::int32_t z) {
    return R"({"surfaceId":")" + std::string(floor) + R"(","slotX":")" + std::to_string(x) + R"(","slotZ":")" +
           std::to_string(z) + "\"}";
}

inline std::string patch_text(const std::string& key, level_cells shape, const std::vector<std::string>& records) {
    const auto cells = shape.depth * square_metres, corners = (shape.depth + 1) * (square_metres + 1);
    const auto text = [](const std::vector<std::byte>& bytes) { return "\"" + encode_base64(bytes) + "\""; };
    std::vector<std::byte> presence(cells / 8, std::byte{0xff});
    if (shape.hole)
        presence.at(*shape.hole / 8) ^= std::byte{1} << (*shape.hole % 8);
    auto row = "{\"key\":" + key + R"(,"cellMinX":0,"cellMinZ":)" + std::to_string(shape.min_z) +
               R"(,"width":64,"depth":)" + std::to_string(shape.depth) +
               ",\"heights\":" + text(std::vector<std::byte>(corners * 4)) +
               ",\"cells\":" + text(std::vector<std::byte>(cells * 8)) + ",\"presence\":" + text(presence) +
               R"(,"cornerDependencies":[],"edgeSubdivisions":[],"records":[)";
    for (const auto& record : records)
        row.append(row.back() == '[' ? "" : ",").append(record);
    return row.append("]}");
}

/// A line through lattice points of the floor that the key names.
inline std::string chain(const std::string& id, const std::string& key,
                         const std::vector<std::pair<std::int32_t, std::int32_t>>& points) {
    auto text = R"({"type":"chain","id":")" + id + R"(","kind":0,"sourcePatch":)" + key + ",\"vertices\":[";
    for (const auto& [x, z] : points) {
        text.append(text.back() == '[' ? "" : ",").append(R"({"vertex":{"surfaceId":)");
        text.append(value_of(key, "surfaceId")).append(R"(,"address":{"x":")" + std::to_string(x));
        text.append(R"(","z":")" + std::to_string(z) + R"(","d":1}},"heightUnits":null})");
    }
    return text.append("]}");
}

/// What the made-up map has beside its strips.
enum class wide_form : std::uint8_t {
    strips,
    /// A wall whose two lines stand two squares to the left and to the right of square 0, 0, and the wall itself in the
    /// first square. No mesh can show it.
    long_wall,
    /// Ground up to all four borders of each square in the place of its strip.
    whole_squares,
    /// The same ground, and a footprint of one room outside fills each patch. The room stands in square 0, 0.
    footprints
};

/// Writes a made-up map in both formats, with the models of river. A strip of level ground lies through the middle of
/// each square but two, in one patch, and on the border to the next square in the east a wall stands in both. The patch
/// of square 0, 0 of a second floor with cells of 4 m lies under the squares around 2, 2, with a line of its own there.
class wide_ground {
  public:
    wide_ground(std::filesystem::path folder, const square_window& window, wide_form form)
        : folder_(std::move(folder)) {
        std::filesystem::create_directories(folder_ / "ten/pages");
        std::filesystem::create_directory(folder_ / "ten/pieces");
        const auto settings_bytes = folder_bytes_of(
            indented_form(with_coarse_floor(canonical_line(read_bytes("fixtures/map/format-10/river/map.json")))));
        const folder_settings settings(settings_bytes, map_id, budget_);
        write("ten/map.json", settings_bytes.text());
        std::string patches("[");
        std::vector<square_pieces> squares;
        for (auto z = window.first.z; z <= window.last.z; ++z)
            for (auto x = window.first.x; x <= window.last.x; ++x) {
                if ((x == 2 && z == -3) || (x == 1 && z == -2))
                    continue;
                std::vector<std::string> rows;
                if (x == 0 && z == 0)
                    rows.push_back(coarse_patch());
                rows.push_back(patch_row({x, z}, window, form));
                for (const auto& row : rows)
                    patches.append(patches.size() == 1 ? "" : ",").append(row);
                const std::vector<std::string_view> texts(rows.begin(), rows.end());
                const auto ground = write_ground({x, z}, map_id, texts, budget_);
                write("ten/" + folder_path({folder_kind::ground, {x, z}}).value_or(""), ground);
                squares.push_back({{x, z}, {}, read_ground_piece(folder_bytes_of(ground), {x, z}, map_id, budget_)});
            }
        const map_pieces pieces{settings, {sha256(settings_bytes.bytes), settings_bytes.bytes.size()}, squares, {}};
        const auto pages = write_pages(pieces, models_of("river"), budget_);
        if (const auto* failure = std::get_if<folder_failure>(&pages))
            throw std::runtime_error(describe(*failure));
        for (const auto& page : std::get<std::vector<written_file>>(pages))
            write("ten/" + folder_path(page.name).value_or(""), page.text);

        auto whole = canonical_line(read_bytes("fixtures/map/maps/river/whole.json"));
        whole = changed(whole, {value_of(whole, "surfacePatches"), patches.append("]")});
        whole = changed(whole, {value_of(value_of(whole, "water"), "bodies"), "[]"});
        const auto floor = canonical_items(value_of(whole, "surfaces")).front();
        whole = changed(whole, {value_of(floor, "semanticSha256"), "\"\""});
        write("whole.json", with_coarse_floor(whole));
    }

    [[nodiscard]] std::string nine() const { return text_of(folder_ / "whole.json"); }
    [[nodiscard]] std::string ten() const { return text_of(folder_ / "ten"); }

  private:
    static constexpr std::string_view map_id = "\"river\"";

    static std::string text_of(const std::filesystem::path& path) {
        const auto text = path.u8string();
        return {text.begin(), text.end()};
    }

    /// The map with a second floor whose cells are four times as wide as those of the first one.
    static std::string with_coarse_floor(const std::string& map) {
        const auto floors = value_of(map, "surfaces");
        const std::string floor(canonical_items(floors).front());
        const auto coarse = changed(changed(floor, {R"("id":"floor")", R"("id":"coarse")"}),
                                    {R"("cellUnitMetres":{"numerator":1,)", R"("cellUnitMetres":{"numerator":4,)"});
        return changed(map, {floors, "[" + coarse + "," + floor + "]"});
    }

    static std::string coarse_patch() {
        // The cells lie 144 to 160 m south of the origin.
        const auto key = patch_key("coarse", 0, -1);
        return patch_text(key, {24, 4}, {chain("coarse-wall", key, {{37, -40}, {37, -39}, {37, -38}})});
    }

    static std::string patch_row(square_place square, const square_window& window, wide_form form) {
        const bool long_wall = form == wide_form::long_wall;
        // The rows of the floor run to the south, so its slots count the other way round.
        const auto slot_x = square.x, slot_z = -1 - square.z;
        const auto key = patch_key("floor", slot_x, slot_z);
        const auto at = [&](std::int32_t x) {
            return std::pair{slot_x * square_metres + x, slot_z * square_metres + 32};
        };
        const auto reference = [](const std::string& id, std::int32_t x) {
            return R"({"id":")" + id + R"(","anchor":)" + patch_key("floor", x, -1) + "}";
        };
        std::vector<std::string> records;
        if (long_wall && square == window.first)
            records.push_back(R"({"type":"strip","id":"long-wall","lowerChain":)" + reference("long-left", -2) +
                              ",\"upperChain\":" + reference("long-right", 2) + R"(,"facing":0,"materialId":1})");
        if (long_wall && square.z == 0 && square.x == -2)
            records.push_back(chain("long-left", key, {at(20), at(21)}));
        if (long_wall && square.z == 0 && square.x == 2)
            records.push_back(chain("long-right", key, {at(20), at(21)}));
        if (form == wide_form::footprints)
            add_footprint(records, square, key, reference("outside", 0));
        if (square.x < window.last.x)
            records.push_back(chain("wall_" + std::to_string(square.x) + "_" + std::to_string(square.z), key,
                                    {at(62), at(63), at(64), at(65), at(66)}));
        const bool whole = form == wide_form::whole_squares || form == wide_form::footprints;
        return patch_text(key, whole ? level_cells{0, 64} : level_cells{28, 8}, records);
    }

    static void add_footprint(std::vector<std::string>& records, square_place square, const std::string& key,
                              const std::string& room) {
        if (square == square_place{0, 0})
            records.emplace_back(R"({"type":"space","id":"outside","kind":1,"parent":null,"aliasOf":null,)"
                                 R"("domainTags":[],"walls":[],"portals":[],"links":[]})");
        std::string cells;
        for (std::int32_t cell = 0; cell < square_metres * square_metres; ++cell)
            cells.append(cells.empty() ? "" : ",").append(std::to_string(cell));
        records.push_back(R"({"type":"footprint","id":"outside-)" + std::to_string(square.x) + "_" +
                          std::to_string(square.z) + R"(","space":)" + room + ",\"lattice\":" + key +
                          ",\"slotCells\":[" + cells +
                          R"(],"lower":{"kind":0,"surfaceId":"floor","opening":null},)"
                          R"("upper":{"kind":3,"surfaceId":null,"opening":null}})");
    }

    void write(const std::string& name, std::string_view text) const {
        std::ofstream out(folder_ / name, std::ios::binary);
        out.write(text.data(), static_cast<std::streamsize>(text.size()));
        if (!out.good())
            throw std::runtime_error("a file of the wide map was not written");
    }

    std::filesystem::path folder_;
    folder_budget budget_;
};

} // namespace khaoz::worlddata::map::test_folder
