#pragma once

#include "worlddata/map/asset_requests.hpp"

#include <doctest/doctest.h>

#include <array>
#include <charconv>
#include <fstream>
#include <iterator>
#include <map>
#include <optional>
#include <string>
#include <string_view>

namespace map_verified_trace {

using namespace khaoz::worlddata::map;

inline std::vector<std::string_view> fields(std::string_view line) {
    std::vector<std::string_view> result;
    for (auto end = line.find('\t'); end != std::string_view::npos; end = line.find('\t')) {
        result.push_back(line.substr(0, end));
        line.remove_prefix(end + 1);
    }
    result.push_back(line);
    return result;
}

inline std::string bytes(std::string_view encoded) {
    REQUIRE(encoded.size() % 2 == 0);
    std::string output;
    output.reserve(encoded.size() / 2);
    for (std::size_t i = 0; i < encoded.size(); i += 2) {
        unsigned value = 0;
        const auto* const start = encoded.data() + i;
        const auto result = std::from_chars(start, start + 2, value, 16);
        if (result.ec != std::errc{} || result.ptr != start + 2)
            FAIL("invalid verified asset fixture byte");
        output.push_back(static_cast<char>(value));
    }
    return output;
}

struct scene_case {
    std::string group;
    std::string name;
    std::string scene;
    std::vector<asset_reference> roots;
    std::map<std::string, std::string, std::less<>> files;
    std::vector<std::string> expected;

    [[nodiscard]] std::shared_ptr<const asset_graph> load() const {
        std::vector<std::optional<asset_reference_input>> submitted;
        submitted.reserve(roots.size());
        for (const auto& root : roots)
            submitted.emplace_back(asset_reference_input{root.id, root.path, root.sha256, root.payload_version});
        asset_requests request(submitted);
        while (!request.requests().empty()) {
            const auto& address = *request.requests().front().reference;
            if (const auto found = files.find(address.path); found != files.end()) {
                request.answer(std::as_bytes(std::span(found->second)));
            } else {
                std::ifstream file("fixtures/map/maps/" + scene + "/" + address.path, std::ios::binary);
                REQUIRE(file.is_open());
                const std::string body{std::istreambuf_iterator<char>{file}, {}};
                request.answer(std::as_bytes(std::span(body)));
            }
        }
        if (const auto* error = request.failure()) {
            CAPTURE(static_cast<int>(error->reason));
            CAPTURE(error->resource_id().view());
            FAIL("could not build verified asset byte graph");
        }
        REQUIRE(request.graph());
        return request.graph();
    }
};

template <typename Receive> void visit(Receive receive) {
    std::ifstream input("fixtures/map/verified-assets.tsv");
    REQUIRE(input.is_open());
    scene_case current;
    for (std::string line; std::getline(input, line);) {
        if (!line.empty() && line.back() == '\r')
            line.pop_back();
        const auto parts = fields(line);
        const auto tag = parts.front();
        if (tag == "C") {
            REQUIRE(parts.size() == 4);
            current = {};
            current.group = parts[1];
            current.name = parts[2];
            current.scene = parts[3];
        } else if (tag == "R") {
            REQUIRE(parts.size() == 5);
            current.roots.push_back({std::string(parts[1]), std::string(parts[2]), std::string(parts[3]),
                                     static_cast<std::int32_t>(std::stoi(std::string(parts[4])))});
        } else if (tag == "I") {
            REQUIRE(parts.size() == 3);
            current.files.emplace(parts[1], bytes(parts[2]));
        } else if (tag == "X") {
            if (!receive(current))
                return;
        } else {
            current.expected.push_back(std::move(line));
        }
    }
}

} // namespace map_verified_trace
