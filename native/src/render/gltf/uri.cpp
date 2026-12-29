#include "uri.hpp"

#include "abi/utf8.hpp"
#include "limits.hpp"

#include <algorithm>
#include <array>

namespace khaoz::render::gltf {
namespace {

char lower(char value) noexcept { return value >= 'A' && value <= 'Z' ? static_cast<char>(value - 'A' + 'a') : value; }

bool starts_with_ignoring_case(std::string_view text, std::string_view prefix) noexcept {
    return text.size() >= prefix.size() &&
           std::equal(prefix.begin(), prefix.end(), text.begin(), [](char a, char b) { return lower(a) == lower(b); });
}

constexpr std::array<std::int8_t, 256> base64_values = [] {
    std::array<std::int8_t, 256> values{};
    values.fill(-1);
    constexpr std::string_view alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    for (std::size_t index = 0; index < alphabet.size(); ++index)
        values[static_cast<unsigned char>(alphabet[index])] = static_cast<std::int8_t>(index);
    return values;
}();

// As Convert.FromBase64String reads it, which skips these four white space characters.
std::vector<std::byte> decode_base64(std::string_view text, subject at) {
    std::string digits;
    digits.reserve(text.size());
    for (const char here : text) {
        if (here != ' ' && here != '\t' && here != '\r' && here != '\n')
            digits.push_back(here);
    }
    if (digits.size() % 4 != 0)
        refuse(refusal_reason::data_uri_invalid_base64, at, digits.size(), 4);
    std::size_t padding = 0;
    while (padding < 2 && padding < digits.size() && digits[digits.size() - 1 - padding] == '=')
        ++padding;
    std::vector<std::byte> result;
    result.reserve(digits.size() / 4 * 3);
    std::uint32_t pending = 0;
    unsigned bits = 0;
    for (std::size_t index = 0; index < digits.size() - padding; ++index) {
        const std::int8_t value = base64_values[static_cast<unsigned char>(digits[index])];
        if (value < 0)
            refuse(refusal_reason::data_uri_invalid_base64, at, index);
        pending = (pending << 6U) | static_cast<std::uint32_t>(value);
        bits += 6;
        if (bits >= 8) {
            bits -= 8;
            result.push_back(static_cast<std::byte>((pending >> bits) & 0xFFU));
        }
    }
    return result;
}

int hex_value(char digit) noexcept {
    if (digit >= '0' && digit <= '9')
        return digit - '0';
    const char letter = lower(digit);
    return letter >= 'a' && letter <= 'f' ? letter - 'a' + 10 : -1;
}

// Decoded once. A percent sign without two hex digits stays as it is.
std::string percent_decoded(std::string_view text) {
    std::string result;
    result.reserve(text.size());
    for (std::size_t index = 0; index < text.size(); ++index) {
        if (text[index] == '%' && index + 2 < text.size()) {
            const int high = hex_value(text[index + 1]);
            const int low = hex_value(text[index + 2]);
            if (high >= 0 && low >= 0) {
                result.push_back(static_cast<char>(high * 16 + low));
                index += 2;
                continue;
            }
        }
        result.push_back(text[index]);
    }
    return result;
}

bool forbidden(std::string_view path) noexcept {
    for (std::size_t index = 0; index < path.size(); ++index) {
        const auto byte = static_cast<unsigned char>(path[index]);
        if (byte < 0x20 || byte == 0x7F || byte == ':' || byte == '\\')
            return true;
        // The C1 controls U+0080 to U+009F in their two byte form.
        if (byte == 0xC2 && index + 1 < path.size() && static_cast<unsigned char>(path[index + 1]) <= 0x9F)
            return true;
    }
    return false;
}

bool equals_ignoring_case(std::string_view text, std::string_view name) noexcept {
    return text.size() == name.size() && starts_with_ignoring_case(text, name);
}

// A name Windows opens as a device, whatever stands after its first dot and whatever spaces stand before that.
bool device_name(std::string_view part) {
    std::string_view stem = part.substr(0, part.find('.'));
    while (stem.ends_with(' '))
        stem.remove_suffix(1);
    for (const std::string_view name : {"CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$"}) {
        if (equals_ignoring_case(stem, name))
            return true;
    }
    if (!starts_with_ignoring_case(stem, "COM") && !starts_with_ignoring_case(stem, "LPT"))
        return false;
    const std::string_view port = stem.substr(3);
    // A digit, or one of the superscript digits one to three, which count as digits there.
    return (port.size() == 1 && port.front() >= '0' && port.front() <= '9') || port == "\xC2\xB9" ||
           port == "\xC2\xB2" || port == "\xC2\xB3";
}

} // namespace

bool is_data_uri(std::string_view uri) noexcept { return starts_with_ignoring_case(uri, "data:"); }

std::vector<std::byte> decode_data_uri(std::string_view uri, std::span<const std::string_view> media_types,
                                       subject at) {
    for (const std::string_view type : media_types) {
        if (!starts_with_ignoring_case(uri.substr(5), type))
            continue;
        const std::string_view rest = uri.substr(5 + type.size());
        constexpr std::string_view marker = ";base64,";
        if (starts_with_ignoring_case(rest, marker))
            return decode_base64(rest.substr(marker.size()), at);
    }
    refuse(refusal_reason::data_uri_unsupported, at);
}

relative_path path_of_uri(std::string_view uri, subject at) {
    require_within(limits::string_bytes, uri.size(), at);
    const std::string decoded = percent_decoded(uri);
    if (decoded.starts_with('/'))
        refuse(refusal_reason::external_path_rooted, at);
    if (forbidden(decoded) || !khaoz::abi::valid_utf8(decoded))
        refuse(refusal_reason::external_path_character, at);
    std::vector<std::string_view> kept;
    std::uint32_t levels = 0;
    std::string_view rest = decoded;
    std::string_view last;
    while (!rest.empty()) {
        const std::size_t slash = rest.find('/');
        last = rest.substr(0, slash);
        rest = slash == std::string_view::npos ? std::string_view{} : rest.substr(slash + 1);
        if (last == "..") {
            if (kept.empty())
                ++levels;
            else
                kept.pop_back();
        } else if (!last.empty() && last != ".") {
            // Windows drops a dot or a space at the end, so that the file opened would not be the one named.
            if (last.ends_with('.') || last.ends_with(' '))
                refuse(refusal_reason::external_path_part_ending, at);
            if (device_name(last))
                refuse(refusal_reason::external_path_device_name, at);
            kept.push_back(last);
        }
    }
    // It has to end in the name of a file, not in a folder.
    if (kept.empty() || last.empty() || last == "." || last == ".." || decoded.ends_with('/'))
        refuse(refusal_reason::external_path_names_no_file, at);
    relative_path result{{}, levels};
    for (std::uint32_t level = 0; level < levels; ++level)
        result.path += "../";
    for (std::size_t index = 0; index < kept.size(); ++index) {
        if (index != 0)
            result.path += '/';
        result.path += kept[index];
    }
    return result;
}

} // namespace khaoz::render::gltf
