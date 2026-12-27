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

std::uint32_t next(std::uint32_t seed) noexcept {
    seed ^= seed << 13U;
    seed ^= seed >> 17U;
    return seed ^ (seed << 5U);
}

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

std::string damaged(mutation_rule rule, std::uint32_t seed) {
    auto source = valid({1, 1}, seed, {});
    const auto at = next(seed) % source.size();
    const auto replace = [&](std::string_view target, std::string_view substitute) {
        const auto index = source.find(target);
        REQUIRE(index != std::string::npos);
        source.replace(index, target.size(), substitute);
    };
    constexpr std::array<std::string_view, 7> numbers = {"0", "-1", "65", "2147483648", "1.0", "1e2", "-0"};
    constexpr std::array<std::string_view, 6> texts = {R"("\u2007")", R"("\uD800")", R"("\u0000")",
                                                       R"("other")",  "null",        "[]"};
    constexpr std::array<std::string_view, 5> keys = {R"("Width")", R"("widths")", R"("cellWidth")", R"("w")", R"("")"};
    switch (rule) {
    case mutation_rule::flip:
        source[at] = static_cast<char>(static_cast<unsigned char>(source[at]) ^ (seed % 255U + 1U));
        break;
    case mutation_rule::cut:
        source.resize(at);
        break;
    case mutation_rule::remove:
        source.erase(at, seed % 15U + 1U);
        break;
    case mutation_rule::repeat:
        source.insert(1, R"("width":1,)");
        break;
    case mutation_rule::move: {
        const auto ch = source[at];
        const auto to = seed % source.size();
        const auto original = source;
        source.erase(at, 1).insert(to, 1, ch);
        if (source == original)
            source.insert(0, 1, ' ');
        break;
    }
    case mutation_rule::rename:
        replace(R"("width")", keys[seed % keys.size()]);
        break;
    case mutation_rule::dimension:
        replace(R"("width":1)", std::string(R"("width":)").append(numbers[seed % numbers.size()]));
        break;
    case mutation_rule::surface_text:
        replace(R"("ground")", texts[seed % texts.size()]);
        break;
    case mutation_rule::trailing:
        source.append(seed % 2U == 0 ? " []" : "/*x*/");
        break;
    case mutation_rule::base64:
        replace(R"("heights":")", R"("heights":"!)");
        break;
    default:
        FAIL("Unknown patch mutation rule");
    }
    return source;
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
    inputs.push_back({"at-payload-cap", pad(1'048'576)});
    inputs.push_back({"over-payload-cap", pad(1'048'577)});
    inputs.push_back({"at-depth-cap", nested(16)});
    inputs.push_back({"over-depth-cap", nested(17)});
    inputs.push_back({"over-record-count", count_at_root({sample, "records"}, 43'691)});
    inputs.push_back({"over-dependency-count", count_at_root({sample, "cornerDependencies"}, 5)});
    inputs.push_back({"over-edge-count", count_at_root({sample, "edgeSubdivisions"}, 5)});
    inputs.push_back({"over-vertex-count", with_array({chain, "vertices"}, 4'098)});
    inputs.push_back({"over-slot-count", with_array({opening, "slotCells"}, 4'097)});
    return inputs;
}

} // namespace map_patch_tests
