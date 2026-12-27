#include "typed_value.hpp"

#include <algorithm>
#include <charconv>
#include <limits>

namespace khaoz::worlddata::map {
namespace {

// MapNumericIdJsonConverter names its value by "$", wherever the member stands.
refusal numeric_refusal(refusal_reason reason, bool allow_zero) noexcept {
    return refusal(reason)
        .field_path("$")
        .minimum_integer(allow_zero ? 0 : 1)
        .maximum_integer(std::numeric_limits<std::int64_t>::max());
}

std::int64_t read_identity(const json_value& from, bool allow_zero) {
    constexpr auto malformed = refusal_reason::schema_int64_malformed;
    if (from.kind() != json_kind::string)
        surface_detail::reject_surface(numeric_refusal(malformed, allow_zero));
    const auto text = readable_text(from.string());
    if (text.empty() || text.size() > 19 || (text.size() > 1 && text.front() == '0') ||
        !std::ranges::all_of(text, [](char digit) { return digit >= '0' && digit <= '9'; }))
        surface_detail::reject_surface(numeric_refusal(malformed, allow_zero).actual_text(std::string_view(text)));
    std::int64_t value = 0;
    const bool parsed = std::from_chars(text.data(), text.data() + text.size(), value).ec == std::errc{};
    if (!parsed || (!allow_zero && value == 0)) {
        auto refused =
            numeric_refusal(refusal_reason::value_outside_range, allow_zero).actual_text(std::string_view(text));
        if (parsed)
            refused.actual_integer(value);
        surface_detail::reject_surface(refused);
    }
    return value;
}

} // namespace

void check_numeric_id(const json_value& from, bool allow_zero) { (void)read_identity(from, allow_zero); }

// A checked identity is canonical, so its text is written as it was read.
void write_numeric_id(const json_value& from, form_writer& out) { out.text(readable_text(from.string())); }

} // namespace khaoz::worlddata::map
