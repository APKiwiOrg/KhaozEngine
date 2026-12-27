#include "embedded_patches.hpp"

#include "patch_limits.hpp"
#include "surface_refusal_error.hpp"
#include "typed_value.hpp"

#include "../json/js_escape.hpp"

#include <algorithm>
#include <set>
#include <string>
#include <tuple>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

constexpr std::string_view root_path = "$.surfacePatches";
constexpr std::int64_t max_embedded_patches = 256;
constexpr std::int64_t max_embedded_bytes = 8'388'608;
constexpr std::size_t max_embedded_depth = 16;

refusal over_bytes(std::int64_t actual, std::int64_t limit) noexcept {
    return refusal(reason::work_capacity_exceeded).budget("MaxEmbeddingBytes").actual_byte_count(actual).limit(limit);
}

/// MapSurfaceEmbeddedTokenWriter, which refuses at the first piece of a patch that passes its limit.
class patch_text {
  public:
    explicit patch_text(std::int64_t limit) noexcept : limit_(static_cast<std::size_t>(limit)) {}

    [[nodiscard]] const std::string& bytes() const noexcept { return output_; }

    void value(const json_value& from, std::size_t depth, bool packed) {
        switch (from.kind()) {
        case json_kind::object:
            return object(from, depth);
        case json_kind::array:
            return array(from, depth);
        case json_kind::string:
            return quoted(readable_text(from.string()), packed);
        case json_kind::number:
            return put(from.number());
        case json_kind::boolean: {
            const auto read = from.boolean();
            if (!read)
                refuse_unreadable();
            return put(*read ? "true" : "false");
        }
        case json_kind::null:
            return put("null");
        }
    }

  private:
    void check_depth(std::size_t depth) const {
        if (depth >= max_embedded_depth)
            surface_detail::reject_surface(refusal(reason::work_capacity_exceeded)
                                               .budget("MaxEmbeddingDepth")
                                               .actual_count(static_cast<std::int64_t>(depth) + 1)
                                               .limit(max_embedded_depth));
    }

    void object(const json_value& from, std::size_t depth) {
        check_depth(depth);
        put("{");
        bool first = true;
        from.for_each_member([&](const raw_text& raw, const json_value& member) {
            if (!first)
                put(",");
            first = false;
            const auto name = readable_text(raw);
            quoted(name, false);
            put(":");
            value(member, depth + 1, depth == 0 && (name == "heights" || name == "cells" || name == "presence"));
        });
        put("}");
    }

    void array(const json_value& from, std::size_t depth) {
        check_depth(depth);
        put("[");
        from.for_each_element([&](std::size_t index, const json_value& element) {
            if (index != 0)
                put(",");
            value(element, depth + 1, false);
        });
        put("]");
    }

    void reserve(std::size_t length) const {
        if (length > limit_ - output_.size())
            surface_detail::reject_surface(
                over_bytes(static_cast<std::int64_t>(output_.size()) + static_cast<std::int64_t>(length),
                           static_cast<std::int64_t>(limit_)));
    }

    void put(std::string_view piece) {
        reserve(piece.size());
        output_.append(piece);
    }

    static bool base64(std::string_view text) noexcept {
        if (text.size() % 4 != 0)
            return false;
        for (int padding = 0; padding < 2 && text.ends_with('='); ++padding)
            text.remove_suffix(1);
        return std::ranges::all_of(text, [](char value) {
            return (value >= 'A' && value <= 'Z') || (value >= 'a' && value <= 'z') || (value >= '0' && value <= '9') ||
                   value == '+' || value == '/';
        });
    }

    // C# pays for the quotes and one byte of each UTF-16 unit first, then for escaped pieces of 128 characters.
    void quoted(std::string_view text, bool packed) {
        constexpr std::size_t piece_size = 128;
        reserve(2);
        std::size_t units = 0;
        for (const auto value : text) {
            const auto byte = static_cast<unsigned char>(value);
            units += (byte & 0xc0U) == 0x80U ? 0 : byte >= 0xf0U ? 2 : 1;
        }
        if (units > limit_ - output_.size() - 2)
            surface_detail::reject_surface(
                over_bytes(static_cast<std::int64_t>(output_.size()) + 2 + static_cast<std::int64_t>(units),
                           static_cast<std::int64_t>(limit_)));
        put("\"");
        if (packed && base64(text)) {
            put(text);
        } else {
            std::string piece;
            std::string escaped;
            while (!text.empty()) {
                std::size_t size = 1;
                while (size < text.size() && (static_cast<unsigned char>(text[size]) & 0xc0U) == 0x80U)
                    ++size;
                escaped.clear();
                json::append_escaped(escaped, text.substr(0, size));
                if (piece.size() + escaped.size() > piece_size) {
                    put(piece);
                    piece.clear();
                }
                piece.append(escaped);
                text.remove_prefix(size);
            }
            put(piece);
        }
        put("\"");
    }

    std::string output_;
    std::size_t limit_;
};

} // namespace

std::vector<surface_patch> read_embedded_patches(const std::optional<json_value>& patches) {
    std::vector<surface_patch> result;
    if (!patches)
        return result;
    if (patches->kind() != json_kind::array)
        surface_detail::reject_surface(refusal(reason::schema_array_required).field_path(root_path));
    std::int64_t count = 0;
    patches->for_each_element([&](std::size_t, const json_value&) { ++count; });
    if (count > max_embedded_patches)
        surface_detail::reject_surface(refusal(reason::work_capacity_exceeded)
                                           .field_path(root_path)
                                           .budget("MaxEmbeddedPatches")
                                           .actual_count(count)
                                           .limit(max_embedded_patches));
    std::int64_t remaining = max_embedded_bytes - 2;
    std::set<std::tuple<std::string, std::int64_t, std::int64_t>> keys;
    patches->for_each_element([&](std::size_t at, const json_value& patch) {
        const auto index = static_cast<std::int32_t>(at);
        const auto path = std::string(root_path) + '[' + std::to_string(at) + ']';
        if (patch.kind() != json_kind::object)
            surface_detail::reject_surface(
                refusal(reason::schema_object_required).field_path(std::string_view(path)).index(index));
        if (at != 0) {
            if (remaining < 1)
                surface_detail::reject_surface(
                    over_bytes(max_embedded_bytes - remaining + 1, max_embedded_bytes).field_path(root_path));
            --remaining;
        }
        patch_text text(std::min<std::int64_t>(max_patch_encoded_bytes, remaining));
        text.value(patch, 0, false);
        remaining -= static_cast<std::int64_t>(text.bytes().size());

        // C# looks the key up by its exact name and fails without it.
        std::optional<json_value> found;
        patch.for_each_member([&](const raw_text& raw, const json_value& value) {
            if (readable_text(raw) == "key")
                found = value;
        });
        if (!found || found->kind() == json_kind::null)
            refuse_unreadable();
        const auto key = patch_key_of(*found);
        auto decoded = decode_surface_patch(text.bytes(), key.view());
        if (const auto* error = std::get_if<patch_error>(&decoded))
            surface_detail::reject_surface(error->first);
        if (!keys.emplace(key.surface_id, key.slot_x, key.slot_z).second)
            surface_detail::reject_surface(refusal(reason::identity_duplicate)
                                               .patch(refusal_key(key.view()))
                                               .field_path(std::string_view(path + ".key"))
                                               .index(index));
        result.push_back(std::move(std::get<surface_patch>(decoded)));
    });
    return result;
}

} // namespace khaoz::worlddata::map
