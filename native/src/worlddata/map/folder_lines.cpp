#include "folder_lines.hpp"

#include "folder_numbers.hpp"
#include "map_json.hpp"

#include "../json/dotnet_number_text.hpp"
#include "../json/token_reader.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <cmath>
#include <optional>

namespace khaoz::worlddata::map {
namespace {

bool is_piece(folder_kind kind) noexcept {
    return kind == folder_kind::things || kind == folder_kind::ground || kind == folder_kind::plants;
}

bool is_numbered(folder_kind kind) noexcept { return kind == folder_kind::ids || kind == folder_kind::numbers; }

/// Whether the file belongs to a square or a region.
bool is_placed(folder_kind kind) noexcept {
    return kind != folder_kind::world && kind != folder_kind::models && !is_numbered(kind);
}

std::string_view page_name(folder_kind kind) noexcept {
    switch (kind) {
    case folder_kind::things:
        return "things";
    case folder_kind::ground:
        return "ground";
    case folder_kind::plants:
        return "plants";
    case folder_kind::models:
        return "models";
    case folder_kind::region:
        return "region";
    case folder_kind::reach:
        return "reach";
    case folder_kind::places:
        return "places";
    case folder_kind::ids:
        return "ids";
    case folder_kind::region_numbers:
    case folder_kind::numbers:
        return "numbers";
    default:
        return "world";
    }
}

bool plain(char unit) noexcept {
    return unit >= ' ' && unit <= '~' && std::string_view("\"\\&'+<>`").find(unit) == std::string_view::npos;
}

bool base64_member(std::string_view name) noexcept {
    return name == "heights" || name == "cells" || name == "presence" || name == "density";
}

/// The UTF-16 unit of four capital hex digits.
std::optional<std::uint32_t> hex_unit(std::string_view digits) noexcept {
    std::uint32_t unit = 0;
    for (const char digit : digits) {
        const bool number = digit >= '0' && digit <= '9';
        if (!number && (digit < 'A' || digit > 'F'))
            return std::nullopt;
        unit = unit << 4U | static_cast<std::uint32_t>(digit - (number ? '0' : 'A' - 10));
    }
    return digits.size() == 4 ? std::optional(unit) : std::nullopt;
}

/// Whether a save writes this unit as a hex escape, and not as itself or with its short form.
bool long_escape(std::uint32_t unit) noexcept {
    constexpr std::string_view short_forms("\\\b\t\n\f\r");
    return unit > '~' ||
           (!plain(static_cast<char>(unit)) && short_forms.find(static_cast<char>(unit)) == std::string_view::npos);
}

/// Whether a text without its quotes is escaped as a save does it. It takes no memory, whatever the length.
bool canonical_text(std::string_view raw, bool base64) {
    bool high = false;
    while (!raw.empty()) {
        const char unit = raw.front();
        const bool hex = raw.starts_with("\\u");
        if (high && !hex)
            return false;
        if (hex) {
            const auto value = hex_unit(raw.substr(2, 4));
            if (!value || !long_escape(*value))
                return false;
            // Two halves of one character stand together, and neither stands alone.
            const bool low = *value >= 0xDC00 && *value <= 0xDFFF;
            if (low != high)
                return false;
            high = *value >= 0xD800 && *value <= 0xDBFF;
            raw.remove_prefix(6);
        } else if (unit == '\\') {
            if (raw.size() < 2 || std::string_view("\\btnfr").find(raw[1]) == std::string_view::npos)
                return false;
            raw.remove_prefix(2);
        } else {
            if (!plain(unit) && !(base64 && unit == '+'))
                return false;
            raw.remove_prefix(1);
        }
    }
    return !high;
}

template <typename Number> bool spelled_as(const fp::FpScope& scope, std::string_view text) {
    Number value{};
    if (json::parse_number(scope, text, value) != json::number_status::parsed || !std::isfinite(value))
        return false;
    std::string again;
    json::append_number(scope, again, value);
    return again == text;
}

/// Whether .NET writes this text for some whole number, float or double.
bool canonical_number(std::string_view text) {
    // Longer than any number that .NET writes.
    constexpr std::size_t longest = 32;
    if (text.size() > longest)
        return false;
    if (canonical_int64(text))
        return true;
    const fp::FpScope scope;
    return spelled_as<double>(scope, text) || spelled_as<float>(scope, text);
}

} // namespace

bool canonical_json(std::string_view line) {
    try {
        json::token_reader reader(line, {.strict = true});
        std::size_t used = 0;
        bool first = true;
        bool base64 = false;
        for (auto token = reader.read(); token != json::token::end; token = reader.read()) {
            const bool closes = token == json::token::end_object || token == json::token::end_array;
            const bool opens = token == json::token::start_object || token == json::token::start_array;
            const bool name = token == json::token::name, text = name || token == json::token::string;
            // A comma stands before every value but the first of its container and the one behind a name.
            used += first || closes ? 0U : 1U;
            used += opens || closes ? 1U : reader.text().size() + (name ? 3U : text ? 2U : 0U);
            if (text && !canonical_text(reader.text(), base64 && !name))
                return false;
            if (token == json::token::number && !canonical_number(reader.text()))
                return false;
            first = opens || name;
            base64 = name && base64_member(reader.text());
        }
        return used == line.size();
    } catch (const json::read_error&) {
        return false;
    }
}

std::string_view folder_gap(folder_kind kind) noexcept { return is_piece(kind) ? "\n\n" : "\n"; }

std::string folder_head(const folder_file& file, std::string_view map_id) {
    auto head = std::string("{\"formatVersion\":10,\"map\":").append(map_id);
    head.append(is_piece(file.kind) ? ",\"piece\":\"" : ",\"page\":\"").append(page_name(file.kind)).append("\"");
    if (is_numbered(file.kind)) {
        head.append(",\"n\":").append(std::to_string(file.n));
    } else if (is_placed(file.kind)) {
        head.append(",\"x\":").append(std::to_string(file.place.x));
        head.append(",\"z\":").append(std::to_string(file.place.z));
    }
    if (file.kind == folder_kind::plants)
        head.append(",\"layer\":").append(std::to_string(file.n));
    return head.append("}");
}

folder_lines::folder_lines(std::string_view text, const folder_file& file, std::string_view map_id)
    : file_(file), gap_(folder_gap(file.kind)) {
    if (!text.ends_with(folder_end_line))
        refuse(folder_fault::cut, 1 + static_cast<std::uint64_t>(std::ranges::count(text, '\n')));
    rows_ = text.substr(0, text.size() - folder_end_line.size());
    if (rows_.empty())
        refuse(folder_fault::malformed, 1);
    first_line_ = 1 + gap_.size();
    check_head(map_id);
}

void folder_lines::refuse(folder_fault fault, std::uint64_t line) const {
    folder_failure answer{fault, file_};
    answer.line = line;
    throw folder_refused(answer);
}

std::string_view folder_lines::next(std::string_view& rest, std::uint64_t line) const {
    const auto end = rest.find('\n');
    if (end == std::string_view::npos || !rest.substr(end).starts_with(gap_))
        refuse(folder_fault::malformed, line);
    const auto row = rest.substr(0, end);
    if (!canonical_json(row))
        refuse(folder_fault::malformed, line);
    rest.remove_prefix(end + gap_.size());
    return row;
}

std::uint64_t folder_lines::count() const noexcept {
    return static_cast<std::uint64_t>(std::ranges::count(rows_, '\n')) / gap_.size();
}

void folder_lines::check_head(std::string_view map_id) {
    const auto head = next(rows_, 1);
    if (!head.starts_with('{'))
        refuse(folder_fault::malformed, 1);
    canonical_walk members(head);
    const auto need = [&](std::string_view name) {
        const auto value = members.maybe(name);
        if (!value)
            refuse(folder_fault::malformed, 1);
        return *value;
    };
    const auto owner = [&](std::string_view name, std::int64_t number) {
        if (canonical_int64(need(name)) != number)
            refuse(folder_fault::other_owner, 1);
    };
    if (need("formatVersion") != "10")
        refuse(folder_fault::other_version, 1);
    if (need("map") != map_id)
        refuse(folder_fault::other_map, 1);
    if (canonical_inside(need(is_piece(file_.kind) ? "piece" : "page")) != page_name(file_.kind))
        refuse(folder_fault::other_owner, 1);
    if (is_numbered(file_.kind)) {
        owner("n", file_.n);
    } else if (is_placed(file_.kind)) {
        owner("x", file_.place.x);
        owner("z", file_.place.z);
    }
    if (file_.kind == folder_kind::plants) {
        owner("layer", file_.n);
        layer_id_ = need("id");
        if (!layer_id_.starts_with('"'))
            refuse(folder_fault::malformed, 1);
    }
    if (const auto mark = file_.kind == folder_kind::things ? members.maybe("mark") : std::nullopt) {
        const auto count = canonical_int64(*mark);
        if (!count || *count < 1 || *count > last_square_count)
            refuse(folder_fault::malformed, 1);
        mark_ = static_cast<std::int32_t>(*count);
    }
    if (!members.done())
        refuse(folder_fault::malformed, 1);
}

} // namespace khaoz::worlddata::map
