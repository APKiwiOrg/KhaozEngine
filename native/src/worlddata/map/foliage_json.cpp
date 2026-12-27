#include "foliage_json.hpp"

#include "map_json.hpp"
#include "typed_value.hpp"
#include "wide_integer.hpp"

#include "../json/js_escape.hpp"
#include "../json/json_reader.hpp"

#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <string_view>
#include <type_traits>

namespace khaoz::worlddata::map::foliage {
namespace {

std::size_t scalar_width(std::string_view text) {
    if (text.front() == '\\') {
        if (text[1] != 'u')
            return 2;
        const bool high_surrogate =
            (text[2] == 'D' || text[2] == 'd') && std::string_view("89abAB").find(text[3]) != std::string_view::npos;
        return high_surrogate ? 12 : 6;
    }
    const auto lead = static_cast<unsigned char>(text.front());
    return lead < 0x80U ? 1 : lead < 0xE0U ? 2 : lead < 0xF0U ? 3 : 4;
}

bool writes_plain(char ch) {
    return static_cast<unsigned char>(ch) >= 0x20U && static_cast<unsigned char>(ch) < 0x7FU &&
           std::string_view("\"&'+<>`\\").find(ch) == std::string_view::npos;
}

wide_integer power_of_five(unsigned exponent) noexcept {
    wide_integer result(1);
    wide_integer factor(5);
    while (exponent != 0) {
        if ((exponent & 1U) != 0)
            result = result * factor;
        exponent >>= 1U;
        if (exponent != 0)
            factor = factor * factor;
    }
    return result;
}

struct decimal_midpoint {
    wide_integer digits;
    int exponent;
};

decimal_midpoint midpoint_of(std::int64_t odd_mantissa, int binary_exponent) noexcept {
    if (binary_exponent < 0)
        return {wide_integer(odd_mantissa) * power_of_five(static_cast<unsigned>(-binary_exponent)), binary_exponent};
    int exponent = 0;
    while (binary_exponent > 0 && odd_mantissa % 5 == 0) {
        odd_mantissa /= 5;
        --binary_exponent;
        ++exponent;
    }
    wide_integer digits(odd_mantissa);
    digits.shift_left(binary_exponent);
    return {digits, exponent};
}

wide_integer decimal_digits(std::string_view significant) noexcept {
    constexpr std::int64_t batch_base = 1'000'000'000;
    wide_integer result;
    std::int64_t batch = 0;
    std::int64_t scale = 1;
    for (const char digit : significant) {
        if (digit == '.')
            continue;
        batch = batch * 10 + (digit - '0');
        scale *= 10;
        if (scale == batch_base) {
            result = result * wide_integer(scale) + wide_integer(batch);
            batch = 0;
            scale = 1;
        }
    }
    return result * wide_integer(scale) + wide_integer(batch);
}

// Utf8Parser counts fractional leading zeros when marking its digit buffer's discarded tail.
// https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Private.CoreLib/src/System/Buffers/Text/Utf8Parser/Utf8Parser.Number.cs
template <typename Float> Float managed_midpoint(std::string_view token, Float nearest) {
    constexpr bool single = std::is_same_v<Float, float>;
    constexpr std::size_t buffer_digits = single ? 113 : 768;
    constexpr unsigned fraction_bits = single ? 23U : 52U;
    constexpr int exponent_bias = single ? 127 : 1023;
    using bit_type = std::conditional_t<single, std::uint32_t, std::uint64_t>;
    constexpr auto sign_bit = bit_type{1} << (sizeof(bit_type) * 8 - 1);
    constexpr auto implicit_bit = bit_type{1} << fraction_bits;
    const auto bits = std::bit_cast<bit_type>(nearest);
    if ((bits & bit_type{1}) != 0 || token.size() <= buffer_digits)
        return nearest;
    if (token.starts_with('-'))
        token.remove_prefix(1);
    const auto marker = token.find_first_of("eE");
    const auto mantissa = token.substr(0, marker);
    const auto first = mantissa.find_first_not_of("0.");
    const auto last = mantissa.find_last_not_of("0.");
    if (first == std::string_view::npos)
        return nearest;
    const auto point = mantissa.find('.');
    const auto counted_digits = last + 1 - (point < last) - mantissa.starts_with('0');
    const auto significant_digits = last - first + 1 - (first < point && point < last);
    if (counted_digits < buffer_digits || significant_digits > buffer_digits)
        return nearest;

    const auto magnitude = bits & ~sign_bit;
    const int exponent_field = static_cast<int>(magnitude >> fraction_bits);
    const auto fraction = magnitude & (implicit_bit - 1);
    const auto significand = exponent_field == 0 ? fraction : fraction + implicit_bit;
    const auto odd = 2 * static_cast<std::int64_t>(significand) + 1;
    const auto midpoint =
        midpoint_of(odd, std::max(exponent_field, 1) - exponent_bias - static_cast<int>(fraction_bits) - 1);

    const auto fraction_places = point == std::string_view::npos ? 0 : mantissa.size() - point - 1;
    const auto trailing_zeros = mantissa.size() - last - 1 - (point != std::string_view::npos && point > last);
    const auto implicit_exponent =
        static_cast<std::int64_t>(trailing_zeros) - static_cast<std::int64_t>(fraction_places);
    const auto expected_exponent = midpoint.exponent - implicit_exponent;
    std::int64_t exponent = 0;
    if (marker != std::string_view::npos) {
        auto spelling = token.substr(marker + 1);
        if (spelling.starts_with('+'))
            spelling.remove_prefix(1);
        if (!parse_integer(spelling, exponent))
            return nearest;
    }
    if (exponent != expected_exponent ||
        decimal_digits(mantissa.substr(first, last - first + 1)).compare(midpoint.digits) != 0)
        return nearest;
    return std::bit_cast<Float>(static_cast<bit_type>(bits + 1));
}

} // namespace

location location::property(std::string_view name) const {
    auto result = *this;
    if (track_members)
        result.path = member_path(path, name);
    return result;
}

location location::item(std::string_view name, std::size_t position) const {
    auto result = property(name);
    result.path = item_path(result.path, position);
    result.index = static_cast<std::int32_t>(position);
    return result;
}

refusal location::error(reason code) const noexcept {
    refusal result(code);
    if (track_members)
        result.field_path(std::string_view(path));
    if (index)
        result.index(*index);
    if (layer_id)
        result.layer_id(*layer_id);
    if (key)
        result.foliage_chunk_x(key->x).foliage_chunk_z(key->z);
    return result;
}

void location::reject(reason code) const { khaoz::worlddata::map::reject(error(code)); }

std::string_view text_view(const raw_text& raw, std::string& decoded) {
    if (raw.fault != json::text_fault::none)
        refuse_unreadable();
    if (!raw.escaped)
        return raw.raw;
    decoded = json::unescaped(raw.raw);
    return decoded;
}

void require_object(const json_value& value, const location& at) {
    if (value.kind() != json_kind::object)
        at.reject(reason::schema_object_required);
}

std::size_t count_array(const json_value& value, std::string_view name, std::size_t max, const location& at) {
    if (value.kind() != json_kind::array)
        at.property(name).reject(reason::schema_array_required);
    std::size_t count = 0;
    value.for_each_element([&](std::size_t, const json_value&) { ++count; });
    if (count > max)
        khaoz::worlddata::map::reject(at.property(name)
                                          .error(reason::work_capacity_exceeded)
                                          .budget(name)
                                          .actual_count(static_cast<std::int64_t>(count))
                                          .limit(static_cast<std::int64_t>(max)));
    return count;
}

std::size_t encoded_text_size(const raw_text& token) {
    if (token.fault != json::text_fault::none)
        refuse_unreadable();
    if (!token.escaped && std::ranges::all_of(token.raw, writes_plain))
        return token.raw.size() + 2;
    // JsonElement writes decoded strings with the default encoder. Bound scratch even for a single huge token.
    constexpr std::size_t slice_size = 1024;
    auto raw = token.raw;
    std::string escaped;
    std::string decoded;
    std::size_t bytes = 2;
    while (!raw.empty()) {
        std::size_t width = 0;
        while (width < std::min(raw.size(), slice_size))
            width += scalar_width(raw.substr(width));
        const auto slice = raw.substr(0, width);
        escaped.clear();
        json::append_escaped(escaped, text_view({slice, token.escaped, json::text_fault::none}, decoded));
        bytes += escaped.size();
        raw.remove_prefix(width);
    }
    return bytes;
}

std::size_t compact_byte_count(const json_value& value) {
    using json::token;
    auto reader = value.tokens();
    const auto initial_depth = reader.depth();
    struct container {
        bool object = false;
        bool seen = false;
    };
    std::array<container, json::default_json_depth> containers{};
    std::size_t bytes = 0;
    do {
        const auto depth = reader.depth() - initial_depth;
        const auto kind = reader.read();
        const bool closes = kind == token::end_array || kind == token::end_object;
        if (depth != 0 && !closes) {
            auto& enclosing = containers[depth - 1];
            if (kind == token::name || !enclosing.object)
                bytes += std::exchange(enclosing.seen, true);
        }
        switch (kind) {
        case token::start_array:
        case token::start_object:
            containers[depth] = {kind == token::start_object, false};
            [[fallthrough]];
        case token::end_array:
        case token::end_object:
            ++bytes;
            break;
        case token::name:
            ++bytes;
            [[fallthrough]];
        case token::string:
            bytes += encoded_text_size({reader.text(), reader.escaped(), reader.fault()});
            break;
        case token::number:
        case token::boolean:
        case token::null:
            bytes += reader.text().size();
            break;
        default:
            throw json::read_error{};
        }
    } while (reader.depth() > initial_depth);
    return bytes;
}

digest256 parse_digest(std::string_view text) {
    const auto digit = [](char value) {
        if (value >= '0' && value <= '9')
            return value - '0';
        if (value >= 'a' && value <= 'f')
            return value - 'a' + 10;
        return -1;
    };
    const auto reject = [&] { khaoz::worlddata::map::reject(refusal(reason::digest_malformed).actual_hash(text)); };
    digest256 result{};
    if (text.size() != result.size() * 2)
        reject();
    for (std::size_t index = 0; index < result.size(); ++index) {
        const int high = digit(text[index * 2]);
        const int low = digit(text[index * 2 + 1]);
        if (high < 0 || low < 0)
            reject();
        result[index] = static_cast<std::byte>(high * 16 + low);
    }
    return result;
}

std::string_view values::text(const json_value& value, const location& at) const {
    if (value.kind() != json_kind::string)
        at.reject(reason::schema_value_required);
    std::string decoded;
    return result_.intern(text_view(value.string(), decoded));
}

std::optional<double> values::number(const json_value& value) const {
    if (value.kind() != json_kind::number)
        return std::nullopt;
    double result = 0;
    const auto token = value.number();
    if (json::parse_number(fp_, token, result) == json::number_status::parsed && std::isfinite(result))
        return managed_midpoint(token, result);
    return std::nullopt;
}

float values::finite(const json_value& value, const location& at) const {
    if (value.kind() == json_kind::number) {
        float result = 0;
        const auto token = value.number();
        if (json::parse_number(fp_, token, result) == json::number_status::parsed && std::isfinite(result))
            return managed_midpoint(token, result);
    }
    auto detail = at.error(reason::value_nonfinite);
    if (const auto actual = number(value))
        detail.actual_number(*actual);
    khaoz::worlddata::map::reject(detail);
}

std::int64_t values::integer_in(const json_value& value, const location& at, std::int64_t minimum,
                                std::int64_t maximum) const {
    const bool numeric = value.kind() == json_kind::number;
    const auto actual = numeric ? whole_of(value) : std::nullopt;
    if (actual && *actual >= minimum && *actual <= maximum && (minimum < 0 || !value.number().starts_with('-')))
        return *actual;
    auto detail = at.error(reason::value_outside_range).minimum_integer(minimum).maximum_integer(maximum);
    if (actual)
        detail.actual_integer(*actual);
    if (const auto real = number(value))
        detail.actual_number(*real);
    khaoz::worlddata::map::reject(detail);
}

std::int32_t values::integer(const json_value& value, const location& at) const {
    return static_cast<std::int32_t>(
        integer_in(value, at, std::numeric_limits<std::int32_t>::min(), std::numeric_limits<std::int32_t>::max()));
}

std::uint16_t values::material_id(const json_value& value, const location& at) const {
    return static_cast<std::uint16_t>(integer_in(value, at, 0, std::numeric_limits<std::uint16_t>::max()));
}

bool values::boolean(const json_value& value, const location& at) {
    if (value.kind() != json_kind::boolean)
        at.reject(reason::schema_boolean_required);
    return value.boolean();
}

void values::version(const json_value& value, const location& at) const {
    const auto actual = integer(value, at);
    if (actual != 1)
        khaoz::worlddata::map::reject(
            at.error(reason::schema_payload_version_unsupported).actual_version(actual).supported_versions({1}));
}

} // namespace khaoz::worlddata::map::foliage
