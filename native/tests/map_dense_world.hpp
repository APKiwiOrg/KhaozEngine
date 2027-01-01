#pragma once

#include "map_loose_pieces.hpp"

#include "worlddata/common/base64.hpp"
#include "worlddata/map/folder_numbers.hpp"
#include "worlddata/map/folder_page_set.hpp"
#include "worlddata/map/folder_writing.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <memory>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map::test_folder {

/// The size of a dense world in squares, and the objects in each of them.
struct dense_size {
    std::int32_t squares_x;
    std::int32_t squares_z;
    std::int32_t objects;
    std::size_t floors = 4;
};

/// Writes a made-up world about as full as a built one. Each square has a floor over all its cells, three small floors
/// and many objects, some of them across its border. The writer makes the pages from the pieces.
class dense_world {
  public:
    dense_world(std::filesystem::path folder, const dense_size& size)
        : folder_(std::move(folder)), settings_bytes_(folder_bytes_of(settings_text(size.floors))),
          settings_(settings_bytes_, map_id, budget_), form_(settings_.members()) {
        std::filesystem::create_directories(folder_ / "pages");
        std::filesystem::create_directory(folder_ / "pieces");
        write({folder_kind::settings}, settings_bytes_.text());
        const auto big = floor_text(square_metres), small = floor_text(16);
        for (std::int32_t z = 0; z < size.squares_z; ++z)
            for (std::int32_t x = 0; x < size.squares_x; ++x)
                add_square({x, z}, size, big, small);
        const map_pieces pieces{settings_, {sha256(settings_bytes_.bytes), settings_bytes_.bytes.size()}, squares_, {}};
        const auto pages = write_pages(pieces, models_of("yard"), budget_);
        if (const auto* failure = std::get_if<folder_failure>(&pages))
            throw std::runtime_error(describe(*failure));
        for (const auto& page : std::get<std::vector<written_file>>(pages))
            write(page.name, page.text);
    }

    [[nodiscard]] std::uint64_t files() const noexcept { return files_; }
    [[nodiscard]] std::uint64_t bytes() const noexcept { return bytes_; }

    /// The n-th object of a square, counted from 1. The names stand in the order of the numbers.
    static std::string object_id(square_place square, std::int32_t n) {
        return "o_" + std::to_string(square.x) + "_" + std::to_string(square.z) + "_" + std::to_string(10'000 + n);
    }

  private:
    static constexpr std::string_view map_id = "\"yard\"";

    static std::string floor_id(std::size_t n, std::size_t floors) {
        return "\"floor_" + std::to_string(floors > 10 ? 1'000 + n : n) + "\"";
    }

    /// The settings of a public map with floors of their own.
    static std::string settings_text(std::size_t floors) {
        const auto line = canonical_line(read_bytes("fixtures/map/format-10/yard/map.json"));
        const auto old = value_of(line, "surfaces");
        const std::string row(canonical_items(old)[1]);
        std::string all("[");
        for (std::size_t n = 0; n < floors; ++n)
            all.append(n == 0 ? "" : ",").append(changed(row, {value_of(row, "id"), floor_id(n, floors)}));
        // The plants of the public map grow on one of its own floors.
        const auto planted = "\"surfaceId\":" + floor_id(0, floors);
        return indented_form(
            changed_everywhere(changed(line, {old, all.append("]")}), {R"("surfaceId":"ledge")", planted}));
    }

    /// What stands behind the key in the row of a level floor with so many metres on each side.
    static std::string floor_text(std::int32_t side) {
        const auto cells = static_cast<std::size_t>(side) * static_cast<std::size_t>(side);
        const auto corners = static_cast<std::size_t>(side + 1) * static_cast<std::size_t>(side + 1);
        const auto text = [](const std::vector<std::byte>& bytes) { return "\"" + encode_base64(bytes) + "\""; };
        // One bit for each cell in whole words of 64 bits.
        std::vector<std::byte> presence((cells + 63) / 64 * 8);
        for (std::size_t cell = 0; cell < cells; ++cell)
            presence[cell / 8] |= std::byte{1} << (cell % 8);
        const auto metres = std::to_string(side);
        return R"(,"cellMinX":0,"cellMinZ":0,"width":)" + metres + ",\"depth\":" + metres +
               ",\"heights\":" + text(std::vector<std::byte>(corners * 4)) +
               ",\"cells\":" + text(std::vector<std::byte>(cells * 8)) + ",\"presence\":" + text(presence) +
               R"(,"cornerDependencies":[],"edgeSubdivisions":[],"records":[]})";
    }

    void add_square(square_place square, const dense_size& size, std::string_view big, std::string_view small) {
        std::vector<std::string> texts;
        texts.reserve(static_cast<std::size_t>(size.objects) + size.floors);
        square_rows rows;
        // A roof is 4 metres wide, so it reaches over the border of the square when it stands near it.
        constexpr std::array<std::string_view, 4> models{"item", "doorway", "item", "roof"};
        for (std::int32_t n = 1; n <= size.objects; ++n) {
            const auto place = [&](std::int32_t axis, std::int32_t step) {
                return std::to_string(axis * square_metres + n * step % square_metres) + ".25";
            };
            const auto number = number_of({square, n}).value_or(0);
            texts.push_back("{\"id\":\"" + object_id(square, n) + "\",\"kind\":\"item\",\"x\":" + place(square.x, 7) +
                            ",\"z\":" + place(square.z, 11) + R"(,"y":0,"yaw":0,"scale":1,"tags":[],"numericId":")" +
                            std::to_string(number) + "\",\"assetId\":\"" +
                            std::string(models[static_cast<std::size_t>(n) % models.size()]) + "\"}");
            rows.things[static_cast<std::size_t>(thing_list::placement)].push_back(texts.back());
        }
        for (std::size_t n = 0; n < size.floors; ++n) {
            // The rows of these floors run to the south, so the slots count the other way round.
            texts.push_back("{\"key\":{\"surfaceId\":" + floor_id(n, size.floors) + ",\"slotX\":\"" +
                            std::to_string(square.x) + "\",\"slotZ\":\"" + std::to_string(-1 - square.z) + "\"}" +
                            std::string(n == 0 ? big : small));
            rows.patches.push_back(texts.back());
        }
        const auto things = write_things(square, map_id, size.objects, rows, budget_);
        const auto ground = write_ground(square, map_id, rows.patches, budget_);
        write({folder_kind::things, square}, things);
        write({folder_kind::ground, square}, ground);
        squares_.push_back({square, read_things_piece(folder_bytes_of(things), square, map_id, form_, budget_),
                            read_ground_piece(folder_bytes_of(ground), square, map_id, budget_)});
    }

    void write(const folder_file& name, std::string_view text) {
        std::ofstream out(folder_ / folder_path(name).value_or(""), std::ios::binary);
        out.write(text.data(), static_cast<std::streamsize>(text.size()));
        if (!out.good())
            throw std::runtime_error("a file of the dense world was not written");
        ++files_;
        bytes_ += text.size();
    }

    std::filesystem::path folder_;
    folder_budget budget_;
    folder_bytes settings_bytes_;
    folder_settings settings_;
    row_form form_;
    std::vector<square_pieces> squares_;
    std::uint64_t files_ = 0;
    std::uint64_t bytes_ = 0;
};

} // namespace khaoz::worlddata::map::test_folder
