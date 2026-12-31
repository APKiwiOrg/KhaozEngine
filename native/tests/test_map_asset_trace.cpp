#include "worlddata/map/asset_requests.hpp"
#include "worlddata/map/root_surfaces.hpp"

#include <doctest/doctest.h>

#include <algorithm>

#include <array>
#include <bit>
#include <charconv>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <initializer_list>
#include <iterator>
#include <map>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::map;

std::string hex(std::string_view input) {
    constexpr std::string_view digits = "0123456789abcdef";
    std::string encoded;
    encoded.reserve(input.size() * 2);
    for (char byte : input) {
        const auto value = static_cast<unsigned char>(byte);
        encoded.push_back(digits[value >> 4U]);
        encoded.push_back(digits[value & 15U]);
    }
    return encoded;
}

std::optional<std::string> unhex(std::string_view input) {
    if (input == "-")
        return std::nullopt;
    REQUIRE(input.size() % 2 == 0);
    std::string decoded;
    decoded.reserve(input.size() / 2);
    for (std::size_t at = 0; at < input.size(); at += 2) {
        unsigned value = 0;
        const auto result = std::from_chars(input.data() + at, input.data() + at + 2, value, 16);
        REQUIRE(result.ec == std::errc{});
        decoded.push_back(static_cast<char>(value));
    }
    return decoded;
}

template <typename Int> std::string hex_number(Int value) {
    std::array<char, sizeof(Int) * 2> digits{};
    const auto end = std::to_chars(digits.data(), digits.data() + digits.size(), value, 16).ptr;
    const auto used = static_cast<std::size_t>(end - digits.data());
    return std::string(digits.size() - used, '0').append(digits.data(), used);
}

std::string row(std::initializer_list<std::string_view> columns) {
    std::string text;
    bool first = true;
    for (const auto column : columns) {
        if (!std::exchange(first, false))
            text.push_back('\t');
        text.append(column);
    }
    return text;
}

template <typename Range, typename Format> std::string list(const Range& values, Format format) {
    std::string text;
    bool first = true;
    for (const auto& value : values) {
        if (!std::exchange(first, false))
            text.push_back(',');
        text += format(value);
    }
    return text;
}

std::string optional_text(const std::optional<std::string>& value) { return value ? hex(*value) : "-"; }

std::string bounds(const asset_bounds& box) {
    const auto component = [](float value) { return hex_number(std::bit_cast<std::uint32_t>(value)); };
    return list(box.minimum, component) + "," + list(box.maximum, component);
}

std::string optional_bounds(const std::optional<asset_bounds>& box) { return box ? bounds(*box) : "-"; }

std::string asset_row(const asset_descriptor& asset) {
    return row({"A", hex(asset.id), hex(asset.mesh_resource_id), optional_text(asset.collision_resource_id),
                optional_text(asset.selection_resource_id), list(asset.support_resource_ids, hex),
                list(asset.material_resource_ids, hex), list(asset.lod_resource_ids, hex),
                list(asset.light_resource_ids, hex),
                hex_number(std::bit_cast<std::uint32_t>(asset.source_units_to_metres)), bounds(asset.render_bounds),
                optional_bounds(asset.lod_bounds), optional_bounds(asset.light_bounds), hex(asset.source),
                hex(asset.license), optional_text(asset.category), asset.textured ? "1" : "0"});
}

std::string error_row(const refusal& error) {
    using enum refusal_field;
    const auto text = [&](refusal_field field, const refusal_text& value) {
        return error.has(field) ? hex(value.view()) : std::string("-");
    };
    const auto integer = [&](refusal_field field, std::int64_t value) {
        return error.has(field) ? std::to_string(value) : std::string("-");
    };
    const auto number = [&](refusal_field field, double value) {
        return error.has(field) ? hex_number(std::bit_cast<std::uint64_t>(value)) : std::string("-");
    };
    std::string versions = "-";
    if (error.has(supported_versions)) {
        versions.clear();
        for (std::size_t index = 0; index < error.supported_versions().size(); ++index) {
            if (index != 0)
                versions += ',';
            versions += std::to_string(error.supported_versions()[index]);
        }
    }
    return row({"E",
                std::to_string(static_cast<std::uint16_t>(error.reason)),
                text(asset_id, error.asset_id()),
                text(resource_id, error.resource_id()),
                text(path, error.path()),
                text(field_path, error.field_path()),
                text(expected_hash, error.expected_hash()),
                text(actual_hash, error.actual_hash()),
                text(digest_kind, error.digest_kind()),
                text(subject_kind, error.subject_kind()),
                text(dependency_id, error.dependency_id()),
                integer(expected_resource_kind, error.expected_resource_kind()),
                integer(actual_resource_kind, error.actual_resource_kind()),
                integer(actual_version, error.actual_version()),
                versions,
                error.has(resource_ids) ? list(*error.resource_ids(), hex) : "-",
                integer(line_number, error.line_number()),
                integer(byte_position_in_line, error.byte_position_in_line()),
                number(actual_number, error.actual_number()),
                number(minimum_number, error.minimum_number()),
                text(storage_path, error.storage_path()),
                integer(document_form, error.document_form())});
}

std::vector<std::string_view> split(std::string_view line) {
    std::vector<std::string_view> fields;
    for (auto end = line.find('\t'); end != std::string_view::npos; end = line.find('\t')) {
        fields.push_back(line.substr(0, end));
        line.remove_prefix(end + 1);
    }
    fields.push_back(line);
    return fields;
}

struct root_line {
    std::optional<std::string> id;
    std::optional<std::string> path;
    std::optional<std::string> sha256;
    std::int32_t version = 0;
};

struct input_file {
    std::string status;
    std::string body;
};

class trace_case {
  public:
    std::string name;

    void input(const std::vector<std::string_view>& fields) {
        if (fields[0] == "I") {
            REQUIRE(fields.size() == 4);
            auto path = unhex(fields[1]);
            REQUIRE(path.has_value());
            files_.emplace(std::move(path).value_or(""),
                           input_file{std::string(fields[2]), unhex(fields[3]).value_or("")});
        } else if (fields.size() == 1) {
            roots_.push_back(std::nullopt);
        } else {
            REQUIRE(fields.size() == 5);
            roots_.push_back(root_line{unhex(fields[1]), unhex(fields[2]), unhex(fields[3]),
                                       static_cast<std::int32_t>(std::stol(std::string(fields[4])))});
        }
    }

    [[nodiscard]] std::vector<std::string> run(bool scene) const {
        std::vector<std::optional<asset_reference_input>> roots;
        for (const auto& root : roots_) {
            if (root)
                roots.push_back(asset_reference_input{root->id, root->path, root->sha256, root->version});
            else
                roots.push_back(std::nullopt);
        }
        std::vector<std::string> rows;
        asset_requests requests(roots);
        while (!requests.requests().empty()) {
            const auto& request = requests.requests().front();
            const auto& address = *request.reference;
            rows.push_back(row({"Q", hex(address.id), hex(address.path), hex(address.sha256),
                                std::to_string(address.payload_version)}));
            answer(requests, address, scene);
        }

        if (const auto* error = requests.failure()) {
            REQUIRE_FALSE(requests.graph());
            rows.push_back(error_row(*error));
        } else {
            const auto graph = requests.graph();
            REQUIRE(graph);
            rows.push_back(row({"H", graph->hash()}));
            rows.push_back(row({"O", list(graph->roots(), [](const asset_reference* root) { return hex(root->id); })}));
            for (std::size_t index = 0; index < graph->resource_count(); ++index) {
                const auto& resource = graph->resource_at(index);
                const auto& info = resource.declaration();
                CHECK(graph->find_resource(info.reference.id) == &resource);
                const auto held = resource.payload();
                CHECK((held.empty() || held.size() == resource.byte_count()));
                rows.push_back(row({"D", hex(info.reference.id), std::to_string(static_cast<unsigned>(info.kind)),
                                    hex(info.reference.path), info.reference.sha256,
                                    std::to_string(info.reference.payload_version), list(info.dependencies, hex),
                                    held.empty() ? info.reference.sha256 : hex_text(sha256(held))}));
            }
            for (const auto* asset : graph->assets()) {
                CHECK(graph->find_asset(asset->id) == asset);
                rows.push_back(asset_row(*asset));
            }
        }
        return rows;
    }

  private:
    void answer(asset_requests& requests, const asset_reference& address, bool scene) const {
        if (scene) {
            const auto folder = std::filesystem::path("fixtures/map/maps") / name.substr(0, name.find('/'));
            std::ifstream source(folder / address.path, std::ios::binary);
            REQUIRE(source.is_open());
            const std::string bytes{std::istreambuf_iterator<char>(source), std::istreambuf_iterator<char>()};
            requests.answer(std::as_bytes(std::span(bytes)));
            return;
        }
        const auto found = files_.find(address.path);
        if (found == files_.end() || found->second.status == "unreadable")
            return requests.answer(asset_unavailable{});
        if (found->second.status == "reserved")
            return requests.answer(refusal(refusal_reason::asset_storage_path_reserved)
                                       .resource_id(std::string_view(address.id))
                                       .path("/scene/map.json")
                                       .storage_path("/scene")
                                       .document_form(2));
        REQUIRE(found->second.status == "bytes");
        requests.answer(std::as_bytes(std::span(found->second.body)));
    }

    std::vector<std::optional<root_line>> roots_;
    std::map<std::string, input_file, std::less<>> files_;
};

void check_trace(std::string_view fixture, std::size_t count, bool scene = false) {
    std::ifstream input(std::filesystem::path("fixtures/map") / fixture);
    REQUIRE(input.is_open());
    std::size_t cases = 0;
    trace_case current;
    std::vector<std::string> expected;
    for (std::string line; std::getline(input, line);) {
        if (line.ends_with('\r'))
            line.pop_back();
        const auto fields = split(line);
        if (fields[0] == "C") {
            REQUIRE(fields.size() == 2);
            current = {};
            current.name = fields[1];
            expected.clear();
        } else if (fields[0] == "I" || fields[0] == "R") {
            current.input(fields);
        } else if (fields[0] == "X") {
            CAPTURE(current.name);
            const auto actual = current.run(scene);
            CHECK(actual.size() == expected.size());
            for (std::size_t index = 0; index < std::min(actual.size(), expected.size()); ++index)
                CHECK(actual[index] == expected[index]);
            ++cases;
        } else {
            expected.push_back(line);
        }
    }
    CHECK(cases == count);
}

} // namespace

TEST_CASE("public scenes read and verify the managed asset closure" * doctest::test_suite("map_asset_graph")) {
    check_trace("asset-scenes.tsv", 10, true);
}

TEST_CASE("manifest and graph refusals preserve the managed precedence" * doctest::test_suite("map_asset_graph")) {
    check_trace("asset-directed.tsv", 77);
}

TEST_CASE("seeded asset graphs preserve rows and first refusals" * doctest::test_suite("map_asset_graph_seeds")) {
    check_trace("asset-seeds.tsv", 72);
}
