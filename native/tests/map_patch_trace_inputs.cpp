#include "map_patch_trace.hpp"

#include "worlddata/common/base64.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <charconv>
#include <fstream>
#include <ostream>

namespace map_patch_tests {
namespace {

void pack(std::span<std::byte> output, std::uint32_t value) {
    for (std::size_t byte = 0; byte < output.size(); ++byte)
        output[byte] = static_cast<std::byte>((value >> (byte * 8)) & 0xffU);
}

std::string decode_wire(std::string_view input) {
    if (!input.starts_with("hex:"))
        return std::string(input);
    input.remove_prefix(4);
    REQUIRE(input.size() % 2 == 0);
    std::string bytes;
    for (std::size_t i = 0; i < input.size(); i += 2) {
        unsigned char value = 0;
        const auto end = input.data() + i + 2;
        const auto parsed = std::from_chars(input.data() + i, end, value, 16);
        REQUIRE((parsed.ec == std::errc{} && parsed.ptr == end));
        bytes.push_back(static_cast<char>(value));
    }
    return bytes;
}

std::string zeros(unsigned count) {
    std::string items(count * 2 - 1, '0');
    for (std::size_t i = 1; i < items.size(); i += 2)
        items[i] = ',';
    return items;
}

// An escape makes six canonical bytes of one, so a payload under the cap passes it when it is written.
std::string past_cap_record(std::string_view id) {
    return std::string(R"({"type":"space","id":")")
        .append(id)
        .append(R"(","kind":0,"parent":null,"aliasOf":null,"domainTags":[")")
        .append(300'000, '+')
        .append(R"("],"walls":[],"portals":[],"links":[]})");
}

struct prism_fault {
    std::string_view id;
    std::string_view storey;
    std::string_view lower;
    std::string_view instance = "null";
};

std::string prism_record(prism_fault fault) {
    constexpr std::string_view owner = R"({"id":"r","anchor":{"surfaceId":"g","slotX":"0","slotZ":"0"}})";
    return std::string(R"({"type":"prism","id":")")
        .append(fault.id)
        .append(R"(","payloadVersion":1,"space":)")
        .append(owner)
        .append(R"(,"parent":)")
        .append(owner)
        .append(R"(,"instanceId":)")
        .append(fault.instance)
        .append(R"(,"storeyId":)")
        .append(fault.storey)
        .append(R"(,"footprint":{"frame":{"cellUnitMetres":{"numerator":1,"denominator":1},)")
        .append(R"("heightUnitMetres":{"numerator":1,"denominator":1},"rowDirection":"PositiveZ","datum":"WorldY0"},)")
        .append(R"("rects":[],"rings":[]},"lowerY":)")
        .append(fault.lower)
        .append(R"(,"upperY":1})");
}

struct payload_field {
    std::string_view source;
    std::string_view name;
};

std::string with_array(payload_field entry, unsigned count) {
    std::string result(entry.source);
    const auto field = std::string("\"").append(entry.name).append("\":[");
    const auto begin = result.find(field);
    REQUIRE(begin != std::string::npos);
    const auto start = begin + field.size();
    const auto end = result.rfind("]}", result.size() - 3);
    REQUIRE(end != std::string::npos);
    result.replace(start, end - start, zeros(count));
    return result;
}

std::string count_at_root(payload_field entry, unsigned count) {
    std::string result(entry.source);
    const auto field = std::string("\"").append(entry.name).append("\":[]");
    const auto begin = result.find(field);
    REQUIRE(begin != std::string::npos);
    result.insert(begin + field.size() - 1, zeros(count));
    return result;
}

} // namespace

std::string valid(dimensions size, std::uint32_t seed, std::string_view record) {
    const auto width = static_cast<std::size_t>(size.width);
    const auto depth = static_cast<std::size_t>(size.depth);
    const auto count = width * depth;
    std::vector<std::byte> heights((width + 1) * (depth + 1) * 4);
    std::vector<std::byte> cells(count * 8);
    std::vector<std::byte> presence(((count + 63) / 64) * 8);
    auto height_span = std::span(heights);
    pack(height_span.first(4), seed);
    pack(height_span.last(4), next(seed));
    pack(std::span(cells).first(2), seed >> 16U);
    cells[4] = static_cast<std::byte>(seed & 3U);
    cells[5] = static_cast<std::byte>((seed >> 2U) & 3U);
    cells[6] = static_cast<std::byte>((seed >> 4U) & 31U);
    cells[7] = static_cast<std::byte>((seed >> 9U) % 3U);
    presence[0] = static_cast<std::byte>(seed & 1U);

    using khaoz::worlddata::append_base64;
    std::string bytes = R"({"key":{"surfaceId":"ground","slotX":"0","slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":)";
    bytes.append(std::to_string(width)).append(R"(,"depth":)").append(std::to_string(depth)).append(R"(,"heights":")");
    append_base64(bytes, heights);
    bytes.append(R"(","cells":")");
    append_base64(bytes, cells);
    bytes.append(R"(","presence":")");
    append_base64(bytes, presence);
    bytes.append(R"(","cornerDependencies":[],"edgeSubdivisions":[],"records":[)").append(record).append("]}");
    return bytes;
}

std::vector<input_case> directed() {
    std::ifstream file("fixtures/map/patch-inputs.tsv", std::ios::binary);
    REQUIRE(file.is_open());
    std::string row;
    REQUIRE(static_cast<bool>(std::getline(file, row)));
    REQUIRE((row == "case\tpayload" || row == "case\tpayload\r"));
    std::vector<input_case> inputs;
    while (std::getline(file, row)) {
        if (row.ends_with('\r'))
            row.pop_back();
        const auto delimiter = row.find('\t');
        REQUIRE(delimiter != std::string::npos);
        inputs.push_back({row.substr(0, delimiter), decode_wire(std::string_view(row).substr(delimiter + 1))});
    }
    const auto sample = valid({1, 1}, 0, {});
    const auto pad = [&](std::size_t size) {
        auto bytes = sample;
        bytes.resize(size, ' ');
        return bytes;
    };
    const auto nested = [](unsigned depth) { return std::string(depth, '[') + '0' + std::string(depth, ']'); };
    REQUIRE(inputs.size() > 4);
    const auto chain = inputs[1].wire;
    const auto opening = inputs[4].wire;
    auto escaped = sample;
    escaped.replace(escaped.find("ground"), 6, R"(\u0067round)");
    inputs.push_back({"cut-inside-escape", escaped.substr(0, escaped.find(R"(\u0067)") + 3)});
    inputs.push_back({"cut-before-final-brace", sample.substr(0, sample.size() - 1)});
    inputs.push_back({"at-payload-cap", pad(1'048'576)});
    inputs.push_back({"over-payload-cap", pad(1'048'577)});
    inputs.push_back({"at-depth-cap", nested(16)});
    inputs.push_back({"over-depth-cap", nested(17)});
    inputs.push_back({"over-record-count", count_at_root({sample, "records"}, 43'691)});
    inputs.push_back({"over-dependency-count", count_at_root({sample, "cornerDependencies"}, 5)});
    inputs.push_back({"over-edge-count", count_at_root({sample, "edgeSubdivisions"}, 5)});
    inputs.push_back({"malformed-records-before-reservation", count_at_root({sample, "records"}, 8192)});
    const auto packed = valid({64, 64}, 0, {});
    const auto dependencies = count_at_root({packed, "cornerDependencies"}, 4225);
    const auto subdivisions = count_at_root({dependencies, "edgeSubdivisions"}, 16384);
    inputs.push_back({"malformed-patch-lists", count_at_root({subdivisions, "records"}, 8192)});
    inputs.push_back({"over-vertex-count", with_array({chain, "vertices"}, 4'098)});
    inputs.push_back({"over-slot-count", with_array({opening, "slotCells"}, 4'097)});
    const auto encoded = [&](std::string name, const std::string& records) {
        inputs.push_back({std::move(name), valid({1, 1}, 0, records)});
    };
    encoded("encode-over-cap", past_cap_record("a"));
    encoded("encode-cap-before-blank", past_cap_record("a") + ',' + prism_record({"b", "null", "0"}));
    encoded("encode-cap-before-infinity", past_cap_record("a") + ',' + prism_record({"b", R"("s")", "1e39"}));
    encoded("encode-infinity-before-cap", prism_record({"a", R"("s")", "1e39"}) + ',' + past_cap_record("b"));
    const auto escaped_instance = '"' + std::string(300'000, '+') + '"';
    encoded("encode-cap-before-blank-in-prism", prism_record({"a", "null", "0", escaped_instance}));
    encoded("encode-cap-before-infinity-in-prism", prism_record({"a", R"("s")", "1e39", escaped_instance}));
    auto instance_at_cap = '"' + std::string(174'654, '+') + "aaa\"";
    encoded("encode-infinity-at-cap-in-prism", prism_record({"a", R"("s")", "1e39", instance_at_cap}));
    instance_at_cap.insert(instance_at_cap.size() - 1, 1, 'a');
    encoded("encode-infinity-one-over-cap-in-prism", prism_record({"a", R"("s")", "1e39", instance_at_cap}));
    return inputs;
}

} // namespace map_patch_tests
