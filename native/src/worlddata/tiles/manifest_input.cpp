#include "manifest_input.hpp"

#include "../json/json_reader.hpp"

#include <algorithm>
#include <charconv>
#include <iterator>
#include <system_error>
#include <unordered_set>

namespace khaoz::worlddata::tiles {
namespace {

constexpr std::int32_t supported_version = 1;
constexpr std::string_view version_key = "formatVersion";

struct ordinal_pair {
    char source[5];
    char target[5];
};

// Invariant casing keeps native reads deterministic. The managed loader can miss pairs newer than its host ICU data.
constexpr ordinal_pair ordinal_fold[] = {
#include "ordinal_fold_table.inc"
};

} // namespace

void refusal_detail::set(manifest_input input, khaoz_tiles_refusal_reason code, std::optional<std::string_view> path) {
    *this = {};
    reason = code;
    source_name.emplace(input.source_name);
    if (path)
        field.emplace(*path);
}

std::string folded_member_name(std::string_view key) {
    std::string folded;
    folded.reserve(key.size());
    while (!key.empty()) {
        const auto lead = static_cast<unsigned char>(key.front());
        if (lead < 0x80) {
            folded.push_back(lead >= 'A' && lead <= 'Z' ? static_cast<char>(lead + ('a' - 'A')) : key.front());
            key.remove_prefix(1);
            continue;
        }

        // yyjson has validated the UTF-8. Its byte order sorts scalars in the same order as the generated table.
        const auto scalar = key.substr(0, lead < 0xe0 ? 2 : lead < 0xf0 ? 3 : 4);
        const auto match = std::ranges::lower_bound(
            ordinal_fold, scalar, {}, [](const ordinal_pair& pair) { return std::string_view(pair.source); });
        folded.append(match != std::end(ordinal_fold) && scalar == match->source ? match->target : scalar);
        key.remove_prefix(scalar.size());
    }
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
    std::unordered_set<std::string> keys;
    std::optional<json::node> version;
    bool duplicate = false;
    root.for_each_member_node([&](json::node key, json::node value) {
        if (duplicate)
            return;
        const auto [name, inserted] = keys.insert(folded_member_name(key.string()));
        duplicate = !inserted;
        if (*name == "formatversion")
            version = value;
    });
    if (duplicate) {
        refusal.untyped = refusal_detail::untyped_failure::duplicate_root_key;
        return false;
    }

    if (!version || version->kind() == json::value_kind::null) {
        refusal.set(input, KHAOZ_TILES_REASON_MANIFEST_FORMAT_VERSION_MISSING, version_key);
        return false;
    }
    std::int32_t parsed{};
    const auto text = version->number_text();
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
