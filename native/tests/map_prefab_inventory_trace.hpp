#pragma once

#include "worlddata/map/asset_requests.hpp"
#include "worlddata/map/map_json.hpp"
#include "worlddata/map/prefab_inventory.hpp"
#include "worlddata/map/typed_value.hpp"

#include <doctest/doctest.h>

#include <filesystem>
#include <fstream>
#include <iterator>
#include <ostream>

namespace map_prefab_inventory_trace {

using namespace khaoz::worlddata::map;

template <std::size_t Size> std::array<std::string_view, Size> columns(std::string_view row, char delimiter) {
    std::array<std::string_view, Size> cells{};
    for (std::size_t i = 0; i < Size - 1; ++i) {
        const auto end = row.find(delimiter);
        REQUIRE(end != std::string_view::npos);
        cells[i] = row.substr(0, end);
        row.remove_prefix(end == std::string_view::npos ? 0 : end + 1);
    }
    cells.back() = row;
    return cells;
}

inline std::string file(const std::filesystem::path& path) {
    std::ifstream input(path, std::ios::binary);
    REQUIRE(input.good());
    return {std::istreambuf_iterator<char>(input), {}};
}

inline std::string unhex(std::string_view text) {
    std::string output;
    output.reserve(text.size() / 2);
    for (std::size_t i = 0; i + 1 < text.size(); i += 2) {
        unsigned number = 0;
        const auto result = std::from_chars(text.data() + i, text.data() + i + 2, number, 16);
        REQUIRE(result.ec == std::errc{});
        output.push_back(static_cast<char>(number));
    }
    return output;
}

inline std::string member_text(const json_value& value, std::string_view name) {
    const auto entry = member_named(value, name);
    REQUIRE(entry.has_value());
    return entry ? entry->string().decoded().value_or(std::string{}) : std::string{};
}

template <typename Reply>
std::shared_ptr<const asset_graph> graph(std::span<const std::optional<asset_reference_input>> roots, Reply reply) {
    asset_requests requests(roots);
    while (!requests.requests().empty()) {
        const auto bytes = reply(*requests.requests().front().reference);
        requests.answer(std::as_bytes(std::span(bytes)));
    }
    REQUIRE(requests.failure() == nullptr);
    auto verified = requests.graph();
    REQUIRE(verified != nullptr);
    return verified;
}

template <typename Reply> std::shared_ptr<const asset_graph> document_graph(const map_root& document, Reply reply) {
    const auto reference_rows = document.member("nativeAssets");
    std::vector<asset_reference> addresses;
    if (reference_rows)
        reference_rows->for_each_element([&](std::size_t, const json_value& row) {
            addresses.push_back({member_text(row, "id"), member_text(row, "path"), member_text(row, "sha256"), 1});
        });
    std::vector<std::optional<asset_reference_input>> roots;
    roots.reserve(addresses.size());
    for (const auto& row : addresses)
        roots.emplace_back(asset_reference_input{row.id, row.path, row.sha256, row.payload_version});
    return graph(roots, reply);
}

inline std::shared_ptr<const asset_graph> source(const map_root& document, std::string_view scene,
                                                 const char* packed_file = "fixtures/map/prefab-inventory-files.json") {
    if (scene.starts_with("packed")) {
        const auto packed = file(packed_file);
        const auto index = json_value::document(packed);
        const auto assets = member_named(index, scene);
        REQUIRE(assets.has_value());
        if (assets)
            return document_graph(document,
                                  [&](const asset_reference& row) { return unhex(member_text(*assets, row.path)); });
    }
    return document_graph(document, [&](const asset_reference& row) {
        return file(std::filesystem::path("fixtures/map/maps") / scene / row.path);
    });
}

inline std::shared_ptr<const asset_graph> placement_union_graph(const map_root& document) {
    return document_graph(document, [](const asset_reference& row) {
        const auto folder =
            row.id.starts_with("placement-union-") ? "fixtures/map/placement-cell-union" : "fixtures/map/maps/shore";
        return file(std::filesystem::path(folder) / row.path);
    });
}

} // namespace map_prefab_inventory_trace
