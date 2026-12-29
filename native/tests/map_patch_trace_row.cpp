#include "map_patch_trace.hpp"

#include "worlddata/map/surface_patch.hpp"

#include <doctest/doctest.h>

#include <bit>
#include <ostream>
namespace map_patch_tests {
namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::map;

void append_hex(std::string& result, std::span<const std::byte> bytes) {
    constexpr std::string_view digits = "0123456789abcdef";
    for (const auto byte : bytes) {
        const auto value = std::to_integer<unsigned>(byte);
        result += digits[value >> 4U];
        result += digits[value & 15U];
    }
}

void append(std::string& result, refusal_text input) {
    const auto text = input.view();
    append_hex(result, std::as_bytes(std::span(text.data(), text.size())));
    if (input.truncated())
        result += '+';
}

void append(std::string& result, const refusal_key& input) {
    append(result, input.surface_id);
    result.append(",").append(std::to_string(input.slot_x)).append(",").append(std::to_string(input.slot_z));
}

void append(std::string& result, const refusal_versions& input) {
    for (std::size_t i = 0; i < input.size(); ++i) {
        if (i != 0)
            result += ',';
        result.append(std::to_string(input[i]));
    }
}

void append(std::string& result, const lattice_address& input) {
    result.append(std::to_string(input.x)).append(",").append(std::to_string(input.z));
    result.append(",").append(std::to_string(input.denominator));
}

void append(std::string& result, const refusal_pose& input) {
    for (const auto part : {input.x, input.y, input.z, input.yaw_radians, input.scale})
        result.append(std::to_string(std::bit_cast<std::int64_t>(part))).append(",");
}

void append(std::string& result, const refusal_names& input) {
    for (const auto& name : *input) {
        append_hex(result, std::as_bytes(std::span(name.data(), name.size())));
        result += ',';
    }
}

template <typename Integer> void append(std::string& result, Integer input) { result.append(std::to_string(input)); }

enum class refusal_source : std::uint8_t { reading, finding, writing };

// C#'s byte count of a refused write depends on when its writer empties a buffer, so it is left out.
void write_refusal(std::string& result, const refusal& error, refusal_source source = refusal_source::reading) {
    result.append(source == refusal_source::finding ? "|finding|" : "|");
    append(result, static_cast<unsigned>(error.reason));
#define KHAOZ_MAP_FIELD(type, name)                                                                                    \
    if (error.has(refusal_field::name) &&                                                                              \
        (source != refusal_source::writing || refusal_field::name != refusal_field::actual_byte_count)) {              \
        result.append("|" #name "=");                                                                                  \
        append(result, error.name());                                                                                  \
    }
#include "worlddata/map/refusal_fields.inc"
#undef KHAOZ_MAP_FIELD
}

} // namespace

std::string hash(std::string_view bytes) {
    std::string text;
    append_hex(text, sha256(std::as_bytes(std::span(bytes.data(), bytes.size()))));
    return text;
}

std::string evaluate(std::string_view bytes, bool require_round_trip) {
    constexpr patch_key_view key{"ground", 0, 0};
    const auto decoded = decode_surface_patch(bytes, key);
    if (const auto* error = std::get_if<patch_error>(&decoded)) {
        std::string row = "refused";
        write_refusal(row, error->first);
        for (std::size_t i = 0; i < error->findings.size(); ++i) {
            if (const auto finding = error->findings.at(i))
                write_refusal(row, *finding, refusal_source::finding);
            else
                FAIL("Missing local finding");
        }
        return row;
    }
    const auto& patch = std::get<surface_patch>(decoded);
    const auto encoded = encode_surface_patch(patch);
    if (const auto* error = std::get_if<refusal>(&encoded)) {
        std::string row = "encode|refused";
        write_refusal(row, *error, refusal_source::writing);
        return row;
    }
    const auto& canonical = std::get<std::string>(encoded);
    if (require_round_trip) {
        const auto reopened = decode_surface_patch(canonical, key);
        const auto* result = std::get_if<surface_patch>(&reopened);
        REQUIRE(result != nullptr);
        REQUIRE(std::get<std::string>(encode_surface_patch(*result)) == canonical);
    }
    std::string row = "ok|";
    row.append(hash(canonical));
    row += '|';
    append_hex(row, std::get<digest256>(surface_patch_digest(patch)));
    for (const auto& record : patch.data().records) {
        row += '|';
        append_hex(row, std::get<digest256>(surface_record_digest(key, record)));
    }
    return row;
}

} // namespace map_patch_tests
