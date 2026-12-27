#include "foliage_json.hpp"

#include "member_name.hpp"
#include "typed_value.hpp"

#include "../json/js_escape.hpp"
#include "../json/json_reader.hpp"

#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <string_view>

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

} // namespace

location location::property(std::string_view name) const {
    auto result = *this;
    if (track_members)
        append_property(result.path, name);
    return result;
}

location location::item(std::string_view name, std::size_t position) const {
    auto result = property(name);
    result.path.append("[").append(std::to_string(position)).append("]");
    result.index = static_cast<std::int32_t>(position);
    return result;
}

refusal location::error(reason code) const noexcept {
    refusal result(code);
    result.field_path(std::string_view(path));
    if (index)
        result.index(*index);
    if (layer_id)
        result.layer_id(*layer_id);
    if (key)
        result.foliage_chunk_x(key->x).foliage_chunk_z(key->z);
    return result;
}

void location::reject(reason code) const { surface_detail::reject_surface(error(code)); }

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
        surface_detail::reject_surface(at.property(name)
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
    const auto reject = [&] {
        surface_detail::reject_surface(refusal(reason::digest_malformed).actual_hash(text).field_path("$.foliage"));
    };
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
    if (json::parse_number(fp_, value.number(), result) == json::number_status::parsed && std::isfinite(result))
        return result;
    return std::nullopt;
}

float values::finite(const json_value& value, const location& at) const {
    if (value.kind() == json_kind::number) {
        float result = 0;
        if (json::parse_number(fp_, value.number(), result) == json::number_status::parsed && std::isfinite(result))
            return result;
    }
    auto detail = at.error(reason::value_nonfinite);
    if (const auto actual = number(value))
        detail.actual_number(*actual);
    surface_detail::reject_surface(detail);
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
    surface_detail::reject_surface(detail);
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
        surface_detail::reject_surface(
            at.error(reason::schema_payload_version_unsupported).actual_version(actual).supported_versions({1}));
}

} // namespace khaoz::worlddata::map::foliage
