#include "manifest.hpp"

#include "../json/json_reader.hpp"
#include "common/fp_scope.hpp"

#include <algorithm>
#include <charconv>
#include <exception>
#include <iterator>
#include <string_view>
#include <system_error>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

using json::node;
using json::value_kind;

struct binding_error final : std::exception {
    explicit binding_error(std::string_view field_path) : path(field_path) {}

    std::string path;
};

class dto_value {
  public:
    dto_value(const fp::FpScope& scope, node value, std::string path)
        : scope_(scope), value_(value), path_(std::move(path)) {}

    void read(std::optional<std::string>& result) const {
        if (value_.kind() == value_kind::null) {
            result.reset();
        } else {
            require(value_kind::string);
            result.emplace(value_.string());
        }
    }

    template <typename Integer> void read(Integer& result) const {
        require(value_kind::number);
        const auto text = value_.number_text();
        const auto [end, error] = std::from_chars(text.data(), text.data() + text.size(), result);
        if (error != std::errc{} || end != text.data() + text.size())
            throw binding_error{path_};
    }

    void read(float& result) const {
        require(value_kind::number);
        if (json::parse_number(scope_, value_.number_text(), result) != json::number_status::parsed)
            throw binding_error{path_};
    }

    template <typename Row> void read(std::optional<std::vector<std::optional<Row>>>& result) const {
        if (value_.kind() == value_kind::null) {
            result.reset();
            return;
        }
        require(value_kind::array);
        auto& rows = result.emplace();
        rows.reserve(value_.size());
        for (std::size_t i = 0; i < value_.size(); ++i) {
            const auto item = value_.at(i);
            rows.emplace_back();
            if (item.kind() != value_kind::null)
                dto_value(scope_, item, path_ + '[' + std::to_string(i) + ']').read_row(rows.back());
        }
    }

    void read(manifest& result) const {
        members([&](std::string_view key, const dto_value& member) {
            if (key == "$schema")
                member.read(result.schema);
            else if (key == "formatversion")
                member.read(result.format_version);
            else if (key == "id")
                member.read(result.id);
            else if (key == "displayname")
                member.read(result.display_name);
            else if (key == "tilesize")
                member.read(result.tile_size);
            else if (key == "planecount")
                member.read(result.plane_count);
            else if (key == "planeheight")
                member.read(result.plane_height);
            else if (key == "nextobjectid")
                member.read(result.next_object_id);
            else if (key == "catalogpaths")
                member.read(result.catalog_paths);
            else if (key == "regions")
                member.read(result.regions);
            else if (key == "markers")
                member.read(result.markers);
        });
    }

  private:
    void require(value_kind kind) const {
        if (value_.kind() != kind)
            throw binding_error{path_};
    }

    template <typename Visit> void members(const Visit& visit) const {
        require(value_kind::object);
        value_.for_each_member([&](std::string_view name, node value) {
            visit(folded_member_name(name), dto_value(scope_, value, path_ + '.' + std::string(name)));
        });
    }

    void read_row(std::optional<std::string>& result) const { read(result); }

    void read_row(std::optional<manifest_region>& result) const {
        auto& row = result.emplace();
        members([&](std::string_view key, const dto_value& member) {
            if (key == "rx")
                member.read(row.rx);
            else if (key == "rz")
                member.read(row.rz);
            else if (key == "hash")
                member.read(row.hash);
        });
    }

    void read_row(std::optional<manifest_marker>& result) const {
        auto& row = result.emplace();
        members([&](std::string_view key, const dto_value& member) {
            if (key == "name")
                member.read(row.name);
            else if (key == "x")
                member.read(row.x);
            else if (key == "z")
                member.read(row.z);
            else if (key == "plane")
                member.read(row.plane);
            else if (key == "tags")
                member.read(row.tags);
        });
    }

    const fp::FpScope& scope_;
    node value_;
    std::string path_;
};

bool blank(std::string_view text) {
    constexpr std::string_view extra_spaces[] = {
        "\xc2\x85",     "\xc2\xa0",     "\xe1\x9a\x80", "\xe2\x80\x80", "\xe2\x80\x81", "\xe2\x80\x82", "\xe2\x80\x83",
        "\xe2\x80\x84", "\xe2\x80\x85", "\xe2\x80\x86", "\xe2\x80\x87", "\xe2\x80\x88", "\xe2\x80\x89", "\xe2\x80\x8a",
        "\xe2\x80\xa8", "\xe2\x80\xa9", "\xe2\x80\xaf", "\xe2\x81\x9f", "\xe3\x80\x80",
    };
    while (!text.empty()) {
        if (std::string_view(" \t\n\v\f\r").find(text.front()) != std::string_view::npos) {
            text.remove_prefix(1);
            continue;
        }
        const auto space =
            std::ranges::find_if(extra_spaces, [&](std::string_view candidate) { return text.starts_with(candidate); });
        if (space == std::end(extra_spaces))
            return false;
        text.remove_prefix(space->size());
    }
    return true;
}

bool within_json_depth(node value, unsigned remaining) {
    if (value.kind() != value_kind::array && value.kind() != value_kind::object)
        return true;
    if (remaining == 0)
        return false;
    if (value.kind() == value_kind::array) {
        for (std::size_t i = 0; i < value.size(); ++i)
            if (!within_json_depth(value.at(i), remaining - 1))
                return false;
        return true;
    }
    bool valid = true;
    value.for_each_member(
        [&](std::string_view, node child) { valid = valid && within_json_depth(child, remaining - 1); });
    return valid;
}

bool validate_header(const manifest& decoded, manifest_input input, refusal_detail& refusal) {
    if (decoded.plane_count < 1) {
        refusal.set(input, KHAOZ_TILES_REASON_MANIFEST_PLANE_COUNT_INVALID, "planeCount");
        refusal.plane_count = decoded.plane_count;
    } else if (!(decoded.tile_size > 0.0F)) {
        refusal.set(input, KHAOZ_TILES_REASON_MANIFEST_TILE_SIZE_INVALID, "tileSize");
        refusal.tile_size = decoded.tile_size;
    } else if (!decoded.id || blank(*decoded.id)) {
        refusal.set(input, KHAOZ_TILES_REASON_MANIFEST_ID_MISSING, "id");
    }
    return !refusal.reason;
}

} // namespace

khaoz_status parse_manifest_header(const fp::FpScope& scope, manifest_input input, manifest& result,
                                   refusal_detail& refusal) {
    result = {};
    refusal = {};
    if (!is_manifest_file_input(input.tag))
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    khaoz_status status = KHAOZ_ERROR_INVALID_ARGUMENT;
    try {
        const bool parsed = json::reader::read(input.utf8, [&](const fp::FpScope&, node root) {
            if (!within_json_depth(root, 64)) {
                refusal.set(input, KHAOZ_TILES_REASON_MANIFEST_JSON_MALFORMED);
                return;
            }
            if (!admit_manifest_root(input, root, refusal))
                return;
            manifest decoded;
            dto_value(scope, root, "$").read(decoded);
            if (validate_header(decoded, input, refusal)) {
                decoded.source_name = input.source_name;
                result = std::move(decoded);
                status = KHAOZ_OK;
            }
        });
        if (!parsed)
            refusal.set(input, KHAOZ_TILES_REASON_MANIFEST_JSON_MALFORMED);
    } catch (const binding_error& error) {
        refusal.set(input, KHAOZ_TILES_REASON_MANIFEST_JSON_MALFORMED, error.path);
    }
    return status;
}

} // namespace khaoz::worlddata::tiles
