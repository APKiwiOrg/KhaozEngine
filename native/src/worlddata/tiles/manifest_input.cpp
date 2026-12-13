#include "manifest_input.hpp"

#include "../json/json_reader.hpp"

#include <charconv>
#include <system_error>
#include <unordered_set>

namespace khaoz::worlddata::tiles {
namespace {

constexpr std::int32_t supported_version = 1;
constexpr std::string_view version_key = "formatVersion";

bool has_duplicate_root_key(json::node root) {
    std::unordered_set<std::string> keys;
    bool duplicate = false;
    root.for_each_member(
        [&](std::string_view key, json::node) { duplicate |= !keys.insert(folded_member_name(key)).second; });
    return duplicate;
}

} // namespace

void refusal_detail::set(manifest_input input, khaoz_tiles_refusal_reason code, std::optional<std::string_view> path) {
    *this = {};
    reason = code;
    source_name.emplace(input.source_name);
    if (path)
        field.emplace(*path);
}

std::string folded_member_name(std::string_view key) {
    std::string folded(key);
    for (char& c : folded)
        if (c >= 'A' && c <= 'Z')
            c = static_cast<char>(c + ('a' - 'A'));
    return folded;
}

bool is_manifest_file_input(manifest_input_tag tag) noexcept {
    return tag == manifest_input_tag::original || tag == manifest_input_tag::migrated_original;
}

bool admit_manifest_root(manifest_input input, json::node root, refusal_detail& refusal) {
    if (root.kind() != json::value_kind::object) {
        refusal.set(input, KHAOZ_TILES_REASON_MANIFEST_NOT_OBJECT);
        return false;
    }

    if (input.tag == manifest_input_tag::migrated_original)
        return true;

    // The loader materializes the whole JsonObject dictionary on its first lookup.
    if (has_duplicate_root_key(root)) {
        refusal.untyped = refusal_detail::untyped_failure::duplicate_root_key;
        return false;
    }

    const auto version =
        root.find(version_key, json::duplicate_policy::refuse, json::name_matching::ordinal_ignore_case_ascii);
    if (version.status == json::lookup_status::missing || version.value.kind() == json::value_kind::null) {
        refusal.set(input, KHAOZ_TILES_REASON_MANIFEST_FORMAT_VERSION_MISSING, version_key);
        return false;
    }
    std::int32_t parsed{};
    const auto text = version.value.number_text();
    if (text.empty()) {
        refusal.set(input, KHAOZ_TILES_REASON_MANIFEST_FORMAT_VERSION_NOT_INTEGER, version_key);
        return false;
    }
    const auto [end, error] = std::from_chars(text.data(), text.data() + text.size(), parsed);
    if (error != std::errc{} || end != text.data() + text.size()) {
        refusal.set(input, KHAOZ_TILES_REASON_MANIFEST_FORMAT_VERSION_NOT_INTEGER, version_key);
        return false;
    }
    if (parsed > supported_version) {
        refusal.set(input, KHAOZ_TILES_REASON_MANIFEST_FORMAT_VERSION_UNSUPPORTED);
        refusal.format_version = parsed;
        refusal.supported_format_version = supported_version;
        return false;
    }
    return parsed == supported_version;
}

} // namespace khaoz::worlddata::tiles
