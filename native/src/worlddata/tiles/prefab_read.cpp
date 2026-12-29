#include "prefab_read.hpp"

#include "../common/ordinal_fold.hpp"
#include "../json/json_reader.hpp"
#include "byte_codec.hpp"
#include "file_admission.hpp"
#include "file_limits.hpp"
#include "prefab_write.hpp"
#include "region_scan.hpp"
#include "row_codec.hpp"

#include <array>
#include <charconv>
#include <exception>
#include <optional>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

using json::node;
using json::value_kind;
using i32 = std::int32_t;
using u64 = std::uint64_t;

constexpr std::array<std::string_view, 6> plane_keys{"heightsrelative", "underlay",        "overlay",
                                                     "overlayshape",    "overlayrotation", "settings"};
constexpr std::array<std::string_view, 6> channel_names{"heights",      "underlay",        "overlay",
                                                        "overlayShape", "overlayRotation", "settings"};

using plane_text = std::array<std::optional<std::string_view>, plane_keys.size()>;
template <class T> using slots = std::vector<std::optional<T>>;

struct malformed final : std::exception {};

template <class Visit> void members(node object, const Visit& visit) {
    if (object.kind() != value_kind::object)
        throw malformed{};
    object.for_each_member_node([&](node name, node value) {
        if (name.fault() != json::text_fault::utf8)
            visit(folded_member_name(name.string()), value);
    });
}

std::optional<std::string_view> prefab_text(node value) {
    if (value.kind() == value_kind::null)
        return std::nullopt;
    if (value.kind() != value_kind::string)
        throw malformed{};
    return value.string();
}

nullable_manifest_text owned_text(node value) {
    const auto utf8 = prefab_text(value);
    return utf8 ? nullable_manifest_text(std::string(*utf8)) : std::nullopt;
}

i32 integer(node value) {
    if (value.kind() != value_kind::number)
        throw malformed{};
    const auto digits = value.number_text();
    i32 result = 0;
    const auto [end, error] = std::from_chars(digits.data(), digits.data() + digits.size(), result);
    if (error != std::errc{} || end != digits.data() + digits.size())
        throw malformed{};
    return result;
}

template <class T, class Read> std::optional<slots<T>> list(node value, const Read& read) {
    if (value.kind() == value_kind::null)
        return std::nullopt;
    if (value.kind() != value_kind::array)
        throw malformed{};
    slots<T> result;
    result.reserve(value.size());
    value.for_each_element([&](std::size_t, node item) {
        if (item.kind() == value_kind::null)
            result.emplace_back();
        else
            result.emplace_back(read(item));
    });
    return result;
}

template <class T> T placed(node value) {
    T item;
    if constexpr (std::is_same_v<T, prefab_object>)
        item.archetype_id = std::string{};
    else
        item.name = std::string{};
    members(value, [&](std::string_view key, node field) {
        if (key == "x")
            item.x = integer(field);
        else if (key == "z")
            item.z = integer(field);
        else if (key == "plane")
            item.plane = integer(field);
        else if (key == "tags")
            item.tags = list<manifest_text>(field, owned_text);
        else if constexpr (std::is_same_v<T, prefab_object>) {
            if (key == "archetypeid")
                item.archetype_id = owned_text(field);
            else if (key == "rotation")
                item.rotation = integer(field);
            else if (key == "sizex")
                item.size_x = integer(field);
            else if (key == "sizez")
                item.size_z = integer(field);
        } else if (key == "name")
            item.name = owned_text(field);
    });
    return item;
}

plane_text plane(node value) {
    plane_text channels;
    members(value, [&](std::string_view key, node field) {
        for (std::size_t i = 0; i < plane_keys.size(); ++i)
            if (key == plane_keys[i])
                channels[i] = prefab_text(field);
    });
    return channels;
}

struct prefab_dto {
    nullable_manifest_text name = std::string{};
    i32 width = 0, height = 0, plane_count = 0;
    slots<plane_text> planes;
    slots<prefab_object> objects;
    slots<manifest_marker> markers;
};

prefab_dto read_prefab(node root) {
    prefab_dto dto;
    members(root, [&](std::string_view key, node field) {
        if (key == "name")
            dto.name = owned_text(field);
        else if (key == "width")
            dto.width = integer(field);
        else if (key == "height")
            dto.height = integer(field);
        else if (key == "planecount")
            dto.plane_count = integer(field);
        else if (key == "planes")
            dto.planes = list<plane_text>(field, plane).value_or(slots<plane_text>{});
        else if (key == "objects")
            dto.objects = list<prefab_object>(field, placed<prefab_object>).value_or(slots<prefab_object>{});
        else if (key == "markers")
            dto.markers = list<manifest_marker>(field, placed<manifest_marker>).value_or(slots<manifest_marker>{});
    });
    return dto;
}

bool refuse(refusal_detail& error, khaoz_tiles_refusal_reason reason, const nullable_manifest_text& name) {
    error.reason = reason;
    error.prefab_name = file_text(name);
    return false;
}

bool dimensions(const prefab_dto& dto, refusal_detail& error) {
    if (dto.width < 1 || dto.height < 1) {
        error.width = dto.width;
        error.height = dto.height;
        return refuse(error, KHAOZ_TILES_REASON_PREFAB_SIZE_NON_POSITIVE, dto.name);
    }
    if (dto.plane_count < 1) {
        error.plane_count = dto.plane_count;
        return refuse(error, KHAOZ_TILES_REASON_PREFAB_PLANE_COUNT_NON_POSITIVE, dto.name);
    }
    if (!std::cmp_equal(dto.planes.size(), dto.plane_count)) {
        error.actual_plane_count = static_cast<i32>(dto.planes.size());
        error.expected_plane_count = dto.plane_count;
        return refuse(error, KHAOZ_TILES_REASON_PREFAB_PLANE_COUNT_MISMATCH, dto.name);
    }
    return true;
}

template <class T> bool placements(const slots<T>& items, const prefab_dto& dto, refusal_detail& error) {
    constexpr bool object = std::is_same_v<T, prefab_object>;
    for (std::size_t i = 0; i < items.size(); ++i) {
        const auto& item = items[i];
        if (!item) {
            error.untyped = refusal_detail::untyped_failure::null_reference;
            error.field = std::string(object ? "$.objects[" : "$.markers[") + std::to_string(i) + "]";
            return false;
        }
        const bool outside = item->x < 0 || item->x >= dto.width || item->z < 0 || item->z >= dto.height;
        if (!outside && item->plane >= 0 && item->plane < dto.plane_count)
            continue;
        if constexpr (object)
            error.archetype_id = file_text(item->archetype_id);
        else
            error.marker_name = file_text(item->name);
        error.tile_x = item->x;
        error.tile_z = item->z;
        error.tile_plane = item->plane;
        if (outside) {
            error.width = dto.width;
            error.height = dto.height;
            return refuse(error,
                          object ? KHAOZ_TILES_REASON_PREFAB_OBJECT_OUTSIDE_BOUNDS
                                 : KHAOZ_TILES_REASON_PREFAB_MARKER_OUTSIDE_BOUNDS,
                          dto.name);
        }
        error.plane = item->plane;
        error.plane_count = dto.plane_count;
        return refuse(error,
                      object ? KHAOZ_TILES_REASON_PREFAB_OBJECT_PLANE_OUTSIDE_RANGE
                             : KHAOZ_TILES_REASON_PREFAB_MARKER_PLANE_OUTSIDE_RANGE,
                      dto.name);
    }
    return true;
}

bool write_layer(row_codec::writer& out, std::optional<std::string_view> value, std::size_t channel,
                 std::size_t expected, i32 index, refusal_detail& error) {
    std::vector<std::byte> bytes;
    if (value) {
        const auto failure = decode_layer_base64(*value, {channel_names[channel], {}, index}, expected, bytes);
        if (failure) {
            error.plane = index;
            error.layer_name = channel_names[channel];
            if (failure->actual_bytes) {
                error.reason = KHAOZ_TILES_REASON_LAYER_BYTE_COUNT_MISMATCH;
                error.actual_byte_count = static_cast<i32>(*failure->actual_bytes);
                error.expected_byte_count = static_cast<i32>(failure->expected_bytes);
            } else {
                error.reason = KHAOZ_TILES_REASON_LAYER_BASE64_MALFORMED;
                error.cause = manifest_cause::format;
            }
            return false;
        }
    }
    out.raw_layer(187U + static_cast<std::uint32_t>(channel),
                  value ? std::optional(std::span<const std::byte>(bytes)) : std::nullopt);
    return true;
}

void write_placements(row_codec::writer& out, const prefab_dto& dto) {
    out.number(193, true);
    out.number(194, row_codec::narrow(dto.objects.size()));
    for (const auto& slot : dto.objects) {
        out.number(195, slot.has_value());
        if (!slot)
            continue;
        const auto& item = *slot;
        out.string(196, item.archetype_id);
        out.number(197, item.x);
        out.number(198, item.z);
        out.number(199, item.plane);
        out.number(200, item.rotation);
        out.number(201, item.size_x);
        out.number(202, item.size_z);
        out.tags(203, item.tags);
    }
    out.number(205, true);
    out.number(206, row_codec::narrow(dto.markers.size()));
    for (const auto& slot : dto.markers) {
        out.number(207, slot.has_value());
        if (!slot)
            continue;
        const auto& item = *slot;
        out.string(208, item.name);
        out.number(209, item.x);
        out.number(210, item.z);
        out.number(211, item.plane);
        out.tags(212, item.tags);
    }
}

khaoz_status materialize(const prefab_dto& dto, manifest_input input, prefab_file_rows& result, refusal_detail& error) {
    if (!dimensions(dto, error) || !placements(dto.objects, dto, error) || !placements(dto.markers, dto, error))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (std::cmp_greater(dto.plane_count, file_limits::planes))
        return refuse_file_limit(error, input.source_name,
                                 {"planeCount", static_cast<u64>(dto.plane_count), file_limits::planes});
    const auto width = static_cast<u64>(dto.width);
    const auto height = static_cast<u64>(dto.height);
    const auto tiles = width * height;
    const auto corners = (width + 1) * (height + 1);
    if (corners > file_limits::prefab_samples) {
        refuse(error, KHAOZ_TILES_REASON_PREFAB_FOOTPRINT_TOO_LARGE, dto.name);
        error.width = dto.width;
        error.height = dto.height;
        error.actual = static_cast<std::int64_t>(corners);
        error.limit = file_limits::prefab_samples;
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
    const std::array expected{corners * 2, tiles * 2, tiles * 2, tiles, tiles, tiles};
    row_codec::writer out;
    out.string(180, dto.name);
    out.number(181, dto.width);
    out.number(182, dto.height);
    out.number(183, dto.plane_count);
    out.number(184, true);
    out.number(185, row_codec::narrow(dto.planes.size()));
    for (std::size_t i = 0; i < dto.planes.size(); ++i) {
        const auto& channels = dto.planes[i];
        out.number(186, channels.has_value());
        if (channels)
            for (std::size_t channel = 0; channel < channels->size(); ++channel)
                if (!write_layer(out, (*channels)[channel], channel, static_cast<std::size_t>(expected[channel]),
                                 static_cast<i32>(i), error))
                    return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
    write_placements(out, dto);
    result.rows = out.finish();
    return KHAOZ_OK;
}

} // namespace

khaoz_status parse_prefab(manifest_input input, prefab_file_rows& result, refusal_detail& refusal) {
    khaoz_status status = KHAOZ_ERROR_INVALID_ARGUMENT;
    const auto bind = [&] {
        try {
            return json::reader::read(input.utf8, [&](const auto&, node root) {
                if (root.kind() == value_kind::null)
                    refusal.set(input, KHAOZ_TILES_REASON_PREFAB_EMPTY);
                else
                    status = materialize(read_prefab(root), input, result, refusal);
            });
        } catch (const malformed&) {
            return false;
        } catch (const json::invalid_text&) {
            return false;
        }
    };
    if (!bind()) {
        refusal.set(input, KHAOZ_TILES_REASON_PREFAB_JSON_MALFORMED, prefab_failure_path(input.utf8).value_or("$"));
        refusal.cause = manifest_cause::json;
    } else if (refusal.reason && !refusal.source_name) {
        refusal.source_name.emplace(input.source_name);
    }
    return status;
}

} // namespace khaoz::worlddata::tiles
