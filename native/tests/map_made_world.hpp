#pragma once

#include "map_folder_copy.hpp"

#include "worlddata/map/folder_names.hpp"

#include <algorithm>
#include <cstdint>
#include <filesystem>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map::test_folder {

/// The size of a made-up world. Its first two by two regions are always full and the same in every world.
struct world_size {
    std::int32_t regions_a_side;
    /// The squares in each of the other regions.
    std::int32_t squares_a_region;
};

/// A world of one small object for each square, with the settings and the models of a public map. Only the first
/// regions have their pieces on the disk. The others have only their pages, which name pieces that are not there.
class made_world {
  public:
    explicit made_world(const world_size& size) : size_(size) {
        std::filesystem::create_directory(folder.path / "pages");
        std::filesystem::create_directory(folder.path / "pieces");
        const auto settings = read_bytes("fixtures/map/format-10/yard/map.json");
        const auto models = read_bytes("fixtures/map/format-10/yard/pages/models.jsonl");
        write({"map.json", settings});
        write({"pages/models.jsonl", models});
        std::string start = head("world") + "}\n{\"settings\":" + reference(settings) +
                            "}\n{\"models\":" + reference(models) + "}\n{\"idBuckets\":1}\n";
        for (std::int32_t z = 0; z < size.regions_a_side; ++z)
            for (std::int32_t x = 0; x < size.regions_a_side; ++x)
                start.append(region_row({x, z}));
        start.append(end_line);
        write({"world.jsonl", start});
        opening_bytes = settings.size() + start.size();
    }

    [[nodiscard]] std::string place() const {
        const auto text = folder.path.u8string();
        return {text.begin(), text.end()};
    }

    const map_trace::scratch_folder folder;
    /// The bytes of the start page and of the settings.
    std::uint64_t opening_bytes = 0;

  private:
    static constexpr std::string_view end_line = "{\"end\":true}\n";

    static std::string head(std::string_view page) {
        return R"({"formatVersion":10,"map":"yard","page":")" + std::string(page) + "\"";
    }
    static std::string at(square_place square) {
        return "\"x\":" + std::to_string(square.x) + ",\"z\":" + std::to_string(square.z);
    }
    static std::string id_of(square_place square) {
        return "\"p_" + std::to_string(square.x) + "_" + std::to_string(square.z) + "\"";
    }

    void write(const file_text& file) const {
        std::ofstream out(folder.path / file.name, std::ios::binary);
        out.write(file.text.data(), static_cast<std::streamsize>(file.text.size()));
        REQUIRE(out.good());
    }
    void write_page(square_place region, std::string_view kind, std::string_view text) const {
        write({"pages/r_" + std::to_string(region.x) + "_" + std::to_string(region.z) + "." + std::string(kind) +
                   ".jsonl",
               text});
    }

    [[nodiscard]] std::string piece_of(square_place square, bool on_disk) const {
        const auto x = std::to_string(square.x * square_metres + 1), z = std::to_string(square.z * square_metres + 1);
        const auto text = R"({"formatVersion":10,"map":"yard","piece":"things",)" + at(square) +
                          "}\n\n{\"placement\":{\"id\":" + id_of(square) + R"(,"kind":"item","x":)" + x +
                          ",\"z\":" + z + R"(,"y":0,"yaw":0,"scale":1,"tags":[],"assetId":"item"}})" + "\n\n" +
                          std::string(end_line);
        if (on_disk)
            write({folder_path({folder_kind::things, square}).value_or(""), text});
        return reference(text);
    }

    /// A box of two metres over the border between two squares that stand side by side.
    static std::string border_box(square_place square, square_place owner) {
        constexpr std::int64_t side = std::int64_t{square_metres} * 100;
        const auto x = side * std::max(square.x, owner.x), z = side * square.z;
        return std::to_string(x - 100) + "," + std::to_string(z) + "," + std::to_string(x + 100) + "," +
               std::to_string(z + 100);
    }

    /// Writes the pages of a region and gives its row on the start page.
    [[nodiscard]] std::string region_row(square_place region) const {
        const bool first = region.x < 2 && region.z < 2;
        const auto squares = first ? region_squares * region_squares : size_.squares_a_region;
        const auto digest = std::string(32, 'a');
        auto page = head("region") + "," + at(region) + "}\n";
        auto reach = head("reach") + "," + at(region) + "}\n";
        for (std::int32_t n = 0; n < squares; ++n) {
            const square_place square{region.x * region_squares + n % region_squares,
                                      region.z * region_squares + n / region_squares};
            // Each square is reached from the one beside it in its pair.
            const square_place owner{square.x + (square.x % 2 == 0 ? 1 : -1), square.z};
            page.append("{\"square\":{").append(at(square)).append(",\"things\":").append(piece_of(square, first));
            page.append(R"(,"digests":{"solid":")").append(digest).append("\"},\"reach\":\"").append(digest);
            page.append("\"}}\n");
            reach.append("[\"in\",").append(std::to_string(square.x)).append(",").append(std::to_string(square.z));
            reach.append(",\"placement\",").append(id_of(owner)).append(",null,").append(std::to_string(owner.x));
            reach.append(",").append(std::to_string(owner.z)).append(",").append(border_box(square, owner));
            reach.append(",\"").append(digest).append("\"]\n");
        }
        page.append(end_line);
        reach.append(end_line);
        write_page(region, "region", page);
        write_page(region, "reach", reach);
        return "{\"region\":{" + at(region) + ",\"digest\":\"" + digest + digest + "\",\"region\":" + reference(page) +
               ",\"reach\":" + reference(reach) + "}}\n";
    }

    world_size size_;
};

} // namespace khaoz::worlddata::map::test_folder
