#include "region_read.hpp"

#include "../json/json_reader.hpp"
#include "byte_codec.hpp"
#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <charconv>
#include <exception>
#include <limits>
#include <system_error>
#include <type_traits>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

using json::node;
using json::value_kind;
using i32 = std::int32_t;

constexpr std::array<std::string_view, 6> layer_names{"heights",      "underlay",        "overlay",
                                                      "overlayShape", "overlayRotation", "settings"};
using plane_dto = std::array<nullable_manifest_text, layer_names.size()>;
template <class T> using rows = std::vector<std::optional<T>>;

struct region_dto {
    region_coord coord;
    std::optional<rows<plane_dto>> planes = rows<plane_dto>{};
    std::optional<rows<region_object>> objects = rows<region_object>{};
    std::optional<rows<manifest_marker>> markers = rows<manifest_marker>{};
};

struct malformed final : std::exception {
    explicit malformed(std::string_view location) : path(location) {}
    std::string path;
};

struct member {
    node value;
    std::string path;
    unsigned remaining = 64;

    void require(value_kind kind) const {
        if (value.kind() != kind)
            throw malformed{path};
    }

    template <class T> void read(T& number) const {
        require(value_kind::number);
        const auto text = value.number_text();
        const auto [end, error] = std::from_chars(text.data(), text.data() + text.size(), number);
        if (error != std::errc{} || end != text.data() + text.size())
            throw malformed{path};
    }

    void read(nullable_manifest_text& text) const {
        if (value.kind() == value_kind::null) {
            text.reset();
            return;
        }
        require(value_kind::string);
        text.emplace(std::string(value.string()));
    }

    template <class T> void read(std::optional<rows<T>>& list) const {
        if (value.kind() == value_kind::null) {
            list.reset();
            return;
        }
        require(value_kind::array);
        auto& result = list.emplace();
        result.reserve(value.size());
        value.for_each_element([&](std::size_t index, node element) {
            auto& slot = result.emplace_back();
            if (element.kind() == value_kind::null)
                return;
            const member item{element, path + '[' + std::to_string(index) + ']', remaining - 1};
            if constexpr (std::is_same_v<T, manifest_text>)
                item.read(slot);
            else
                item.read(slot.emplace());
        });
    }

    template <class Visit> void members(const Visit& visit) const {
        require(value_kind::object);
        value.for_each_member([&](std::string_view name, node child) {
            const member field{child, path + '.' + std::string(name), remaining - 1};
            visit(folded_member_name(name), field);
        });
    }

    void skip() const {
        if (!within_json_depth(value, remaining))
            throw malformed{path};
    }

    void read(plane_dto& plane) const {
        members([&](std::string_view key, const member& field) {
            for (std::size_t i = 0; i < layer_names.size(); ++i)
                if (key == folded_member_name(layer_names[i]))
                    return field.read(plane[i]);
            field.skip();
        });
    }

    template <class T> void placement(T& item) const {
        members([&](std::string_view key, const member& field) {
            if (key == "x")
                field.read(item.x);
            else if (key == "z")
                field.read(item.z);
            else if (key == "plane")
                field.read(item.plane);
            else if (key == "tags")
                field.read(item.tags);
            else if constexpr (std::is_same_v<T, region_object>) {
                if (key == "id")
                    field.read(item.id);
                else if (key == "archetypeid")
                    field.read(item.archetype_id);
                else if (key == "rotation")
                    field.read(item.rotation);
                else
                    field.skip();
            } else if (key == "name")
                field.read(item.name);
            else
                field.skip();
        });
    }

    void read(region_object& item) const { placement(item); }
    void read(manifest_marker& item) const { placement(item); }

    void read(region_dto& dto) const {
        members([&](std::string_view key, const member& field) {
            if (key == "rx")
                field.read(dto.coord.rx);
            else if (key == "rz")
                field.read(dto.coord.rz);
            else if (key == "planes")
                field.read(dto.planes);
            else if (key == "objects")
                field.read(dto.objects);
            else if (key == "markers")
                field.read(dto.markers);
            else
                field.skip();
        });
    }
};

std::size_t scalar_length(std::string_view text) {
    if (text.front() != '"')
        return text.find_first_of(" \t\r\n,]}/:");
    for (std::size_t i = 1; i < text.size(); ++i) {
        if (text[i] == '"')
            return i + 1;
        if (text[i] == '\\')
            ++i;
    }
    return text.size();
}

// yyjson rejects the whole document before binding. Keep the last prefix that can be closed
// without inventing a member or value, so an earlier DTO failure still wins.
class binding_prefix {
  public:
    explicit binding_prefix(std::string_view text) : pending_(text), unbound_(text.size()) {}

    [[noreturn]] void diagnose() {
        const auto original = pending_;
        scan_value();
        std::string prefix(original.substr(0, original.size() - unbound_));
        prefix.append(closers_.rbegin(), closers_.rend());
        if (!prefix.empty()) {
            static_cast<void>(json::reader::read(prefix, [](const fp::FpScope&, node root) {
                region_dto dto;
                member{root, "$"}.read(dto);
            }));
        }
        throw malformed{path_};
    }

  private:
    void skip_trivia() {
        while (!pending_.empty()) {
            if (pending_.starts_with("//")) {
                pending_.remove_prefix(std::min(pending_.size(), pending_.find_first_of("\r\n")));
            } else if (pending_.starts_with("/*")) {
                const auto end = pending_.find("*/", 2);
                if (end == std::string_view::npos)
                    return;
                pending_.remove_prefix(end + 2);
            } else if (std::string_view(" \t\r\n").find(pending_.front()) != std::string_view::npos) {
                pending_.remove_prefix(1);
            } else {
                return;
            }
        }
    }

    bool take(char symbol) {
        skip_trivia();
        if (!pending_.starts_with(symbol))
            return false;
        pending_.remove_prefix(1);
        return true;
    }

    bool scalar(std::string* name = nullptr) {
        if (pending_.empty() || (name && pending_.front() != '"'))
            return false;
        const auto token = pending_.substr(0, scalar_length(pending_));
        if (token.empty())
            return false;
        // Utf8JsonReader needs a delimiter to finish a number inside a container.
        if (!closers_.empty() && token.size() == pending_.size() &&
            std::string_view("-0123456789").find(token.front()) != std::string_view::npos)
            return false;
        if (!json::reader::read(token, [&](const fp::FpScope&, node value) {
                if (name)
                    name->assign(value.string());
            }))
            return false;
        pending_.remove_prefix(token.size());
        return true;
    }

    bool scan_value() {
        const bool object = take('{');
        if (!object && !take('[')) {
            if (!scalar())
                return false;
            unbound_ = pending_.size();
            return true;
        }
        if (closers_.size() == 64)
            return false;
        const char close = object ? '}' : ']';
        closers_.push_back(close);
        unbound_ = pending_.size();
        const auto parent = path_.size();
        for (std::size_t index = 0; !take(close); ++index) {
            if (index != 0) {
                if (!take(',')) {
                    if (!object)
                        path_ += '[' + std::to_string(index) + ']';
                    return false;
                }
                if (take(close))
                    break;
            }
            if (object) {
                std::string name;
                if (!scalar(&name) || !take(':'))
                    return false;
                path_ += '.' + name;
            } else {
                path_ += '[' + std::to_string(index) + ']';
            }
            if (!scan_value())
                return false;
            path_.resize(parent);
        }
        closers_.pop_back();
        unbound_ = pending_.size();
        return true;
    }

    std::string_view pending_;
    std::size_t unbound_;
    std::string closers_;
    std::string path_ = "$";
};

struct validation {
    const region_input& input;
    i32 planes;
    refusal_detail& refusal;

    bool fail(khaoz_tiles_refusal_reason reason) const {
        refusal.reason = reason;
        refusal.source_name.emplace(input.source_name);
        return false;
    }

    bool region_error(khaoz_tiles_refusal_reason reason) const {
        refusal.rx = input.requested.rx;
        refusal.rz = input.requested.rz;
        return fail(reason);
    }

    bool missing() const {
        refusal.untyped = refusal_detail::untyped_failure::null_reference;
        return false;
    }

    template <class T>
    bool layer(const plane_dto& dto, i32 plane, std::size_t index, std::optional<std::vector<T>>& destination) const {
        const auto text = file_text(dto[index]);
        if (!text)
            return true;
        std::vector<std::byte> bytes;
        const layer_byte_field field{layer_names[index], input.source_name, plane};
        const auto error = decode_layer_base64(*text, field, 4096 * sizeof(T), bytes);
        if (!error) {
            destination = layer_values<T>(bytes);
            return true;
        }
        refusal.plane = plane;
        refusal.layer_name.emplace(field.layer_name);
        if (!error->actual_bytes) {
            refusal.cause = manifest_cause::format;
            return fail(KHAOZ_TILES_REASON_LAYER_BASE64_MALFORMED);
        }
        refusal.actual_byte_count = static_cast<i32>(*error->actual_bytes);
        refusal.expected_byte_count = static_cast<i32>(error->expected_bytes);
        return fail(KHAOZ_TILES_REASON_LAYER_BYTE_COUNT_MISMATCH);
    }

    template <class T> bool placements(std::optional<rows<T>>& list, rows<T>& result) const {
        if (!list)
            return missing();
        // Region origins wrap as Int32. TileRect checks both exclusive edges only on Contains.
        const auto origin = [](i32 n) { return std::bit_cast<i32>(static_cast<std::uint32_t>(n) * 64U); };
        const i32 x = origin(input.requested.rx);
        const i32 z = origin(input.requested.rz);
        for (auto& item : *list) {
            if (!item)
                return missing();
            if (x > std::numeric_limits<i32>::max() - 64 || z > std::numeric_limits<i32>::max() - 64) {
                refusal.untyped = refusal_detail::untyped_failure::invalid_operation;
                return false;
            }
            const bool outside = item->x < x || item->x >= x + 64 || item->z < z || item->z >= z + 64;
            constexpr bool object = std::is_same_v<T, region_object>;
            if (!outside && item->plane >= 0 && item->plane < planes) {
                if constexpr (object)
                    item->rotation = static_cast<i32>(static_cast<std::uint32_t>(item->rotation) & 3U);
                continue;
            }
            if constexpr (object) {
                refusal.object_id = item->id;
                refusal.archetype_id = file_text(item->archetype_id);
            } else {
                refusal.marker_name = file_text(item->name);
            }
            if (outside) {
                refusal.tile_x = item->x;
                refusal.tile_z = item->z;
                refusal.tile_plane = item->plane;
                return region_error(object ? KHAOZ_TILES_REASON_REGION_OBJECT_OUTSIDE_BOUNDS
                                           : KHAOZ_TILES_REASON_REGION_MARKER_OUTSIDE_BOUNDS);
            }
            refusal.plane = item->plane;
            refusal.plane_count = planes;
            return region_error(object ? KHAOZ_TILES_REASON_REGION_OBJECT_PLANE_OUTSIDE_RANGE
                                       : KHAOZ_TILES_REASON_REGION_MARKER_PLANE_OUTSIDE_RANGE);
        }
        result = std::move(*list);
        return true;
    }

    bool materialize(region_dto& dto, region_block& result) const {
        if (dto.coord != input.requested) {
            refusal.actual_rx = dto.coord.rx;
            refusal.actual_rz = dto.coord.rz;
            return region_error(KHAOZ_TILES_REASON_REGION_COORDINATE_MISMATCH);
        }
        if (!dto.planes)
            return missing();
        if (dto.planes->size() != static_cast<std::size_t>(planes)) {
            refusal.actual_plane_count = static_cast<i32>(dto.planes->size());
            refusal.expected_plane_count = planes;
            return region_error(KHAOZ_TILES_REASON_REGION_PLANE_COUNT_MISMATCH);
        }
        region_block region;
        region.coord = dto.coord;
        for (const auto& slot : *dto.planes) {
            const auto index = static_cast<i32>(region.planes.size());
            auto& p = region.planes.emplace_back();
            if (slot && !(layer(*slot, index, 0, p.heights) && layer(*slot, index, 1, p.underlay) &&
                          layer(*slot, index, 2, p.overlay) && layer(*slot, index, 3, p.overlay_shape) &&
                          layer(*slot, index, 4, p.overlay_rotation) && layer(*slot, index, 5, p.settings)))
                return false;
        }
        if (!placements(dto.objects, region.objects) || !placements(dto.markers, region.markers))
            return false;
        result = std::move(region);
        return true;
    }
};

} // namespace

khaoz_status decode_region_body(const fp::FpScope&, const region_input& input, i32 planes, region_block& result,
                                refusal_detail& refusal) {
    result = {};
    refusal = {};
    if (planes < 1)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const validation check{input, planes, refusal};
    bool accepted = false;
    try {
        const bool parsed = json::reader::read(input.bytes, [&](const fp::FpScope&, node root) {
            if (root.kind() == value_kind::null) {
                check.fail(KHAOZ_TILES_REASON_REGION_FILE_EMPTY);
                return;
            }
            region_dto dto;
            member{root, "$"}.read(dto);
            accepted = check.materialize(dto, result);
        });
        if (!parsed)
            binding_prefix(input.bytes).diagnose();
    } catch (const malformed& error) {
        check.fail(KHAOZ_TILES_REASON_REGION_JSON_MALFORMED);
        refusal.cause = manifest_cause::json;
        refusal.field = error.path;
    }
    return accepted ? KHAOZ_OK : KHAOZ_ERROR_INVALID_ARGUMENT;
}

} // namespace khaoz::worlddata::tiles
