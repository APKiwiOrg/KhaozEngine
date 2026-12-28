#include "region_read.hpp"

#include "../common/ordinal_fold.hpp"
#include "../json/json_reader.hpp"
#include "byte_codec.hpp"
#include "common/fp_scope.hpp"
#include "file_admission.hpp"
#include "file_limits.hpp"
#include "region_draft.hpp"
#include "region_scan.hpp"
#include "tile_math.hpp"

#include <array>
#include <charconv>
#include <exception>
#include <limits>
#include <stdexcept>
#include <system_error>
#include <type_traits>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

using json::node;
using json::value_kind;
using i32 = std::int32_t;

bool placement_edge_overflows(i32 x, i32 z) {
    constexpr i32 last = std::numeric_limits<i32>::max() - region_edge;
    return x > last || z > last;
}

constexpr std::array<std::string_view, 6> layer_names{"heights",      "underlay",        "overlay",
                                                      "overlayShape", "overlayRotation", "settings"};
using plane_dto = std::array<nullable_manifest_text, layer_names.size()>;
template <class T> using rows = std::vector<std::optional<T>>;

struct region_dto {
    region_coord coord;
    std::optional<rows<plane_dto>> planes = rows<plane_dto>{};
    std::size_t plane_count = 0;
    std::optional<rows<region_object>> objects = rows<region_object>{};
    std::optional<rows<manifest_marker>> markers = rows<manifest_marker>{};
};

struct malformed final : std::exception {};

struct member {
    node value;

    void require(value_kind kind) const {
        if (value.kind() != kind)
            throw malformed{};
    }

    template <class T> void read(T& number) const {
        require(value_kind::number);
        const auto text = value.number_text();
        const auto [end, error] = std::from_chars(text.data(), text.data() + text.size(), number);
        if (error != std::errc{} || end != text.data() + text.size())
            throw malformed{};
    }

    void read(nullable_manifest_text& text) const {
        if (value.kind() == value_kind::null) {
            text.reset();
            return;
        }
        require(value_kind::string);
        text.emplace(std::string(value.string()));
    }

    template <class T>
    void read(std::optional<rows<T>>& list, std::size_t retain_limit = std::numeric_limits<std::size_t>::max()) const {
        if (value.kind() == value_kind::null) {
            list.reset();
            return;
        }
        require(value_kind::array);
        auto& result = list.emplace();
        const auto bind = [](node element, std::optional<T>& slot) {
            if (element.kind() == value_kind::null)
                return;
            const member item{element};
            if constexpr (std::is_same_v<T, manifest_text>)
                item.read(slot);
            else
                item.read(slot.emplace());
        };
        if (value.size() > retain_limit) {
            value.for_each_element([&](std::size_t, node element) {
                std::optional<T> scratch;
                bind(element, scratch);
            });
        } else {
            result.reserve(value.size());
            value.for_each_element([&](std::size_t, node element) { bind(element, result.emplace_back()); });
        }
    }

    template <class Visit> void members(const Visit& visit) const {
        require(value_kind::object);
        value.for_each_member_node([&](node name, node child) {
            // Serializer lookup can reject unmatched raw bytes without decoding them, but unescapes names first.
            if (name.fault() != json::text_fault::utf8)
                visit(folded_member_name(name.string()), member{child});
        });
    }

    void read(plane_dto& plane) const {
        members([&](std::string_view key, const member& field) {
            for (std::size_t i = 0; i < layer_names.size(); ++i)
                if (key == folded_member_name(layer_names[i]))
                    return field.read(plane[i]);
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
            } else if (key == "name")
                field.read(item.name);
        });
    }

    void read(region_object& item) const { placement(item); }
    void read(manifest_marker& item) const { placement(item); }

    void read(region_dto& dto, bool disk_limits) const {
        members([&](std::string_view key, const member& field) {
            if (key == "rx")
                field.read(dto.coord.rx);
            else if (key == "rz")
                field.read(dto.coord.rz);
            else if (key == "planes") {
                const auto keep = disk_limits ? std::size_t{file_limits::planes} : field.value.size();
                field.read(dto.planes, keep);
                dto.plane_count = field.value.size();
            } else if (key == "objects")
                field.read(dto.objects);
            else if (key == "markers")
                field.read(dto.markers);
        });
    }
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
    bool layer(const plane_dto& dto, i32 plane, std::size_t index, std::optional<tiles::layer<T>>& destination) const {
        const auto text = file_text(dto[index]);
        if (!text)
            return true;
        std::vector<std::byte> bytes;
        const layer_byte_field field{layer_names[index], input.source_name, plane};
        const auto error = decode_layer_base64(*text, field, 4096 * sizeof(T), bytes);
        if (!error) {
            destination = decode_layer<T>(bytes);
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

    template <class T> bool placements(std::optional<rows<T>>& list, std::vector<T>& result) const {
        if (!list)
            return missing();
        result.reserve(list->size());
        // Region origins wrap as Int32. TileRect checks both exclusive edges only on Contains.
        const i32 x = wrap_multiply(input.requested.rx, region_edge);
        const i32 z = wrap_multiply(input.requested.rz, region_edge);
        for (auto& item : *list) {
            if (!item)
                return missing();
            if (placement_edge_overflows(x, z)) {
                refusal.untyped = refusal_detail::untyped_failure::invalid_operation;
                return false;
            }
            const bool outside = item->x < x || item->x >= x + region_edge || item->z < z || item->z >= z + region_edge;
            constexpr bool object = std::is_same_v<T, region_object>;
            if (!outside && item->plane >= 0 && item->plane < planes) {
                if constexpr (object)
                    item->rotation = static_cast<i32>(static_cast<std::uint32_t>(item->rotation) & 3U);
                result.push_back(std::move(*item));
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
        if (!std::cmp_equal(dto.plane_count, planes)) {
            refusal.actual_plane_count = static_cast<i32>(dto.plane_count);
            refusal.expected_plane_count = planes;
            return region_error(KHAOZ_TILES_REASON_REGION_PLANE_COUNT_MISMATCH);
        }
        if (planes < 1) {
            refusal.untyped = refusal_detail::untyped_failure::argument_out_of_range;
            refusal.field = "planeCount";
            return false;
        }
        if (input.disk_limits && std::cmp_greater(planes, file_limits::planes)) {
            refusal.field = "planeCount";
            refusal.actual = planes;
            refusal.limit = file_limits::planes;
            return region_error(KHAOZ_TILES_REASON_WORLD_FILE_LIMIT_EXCEEDED);
        }
        region_draft region;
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
        result = store_region(std::move(region));
        return true;
    }
};

} // namespace

khaoz_status check_region_file_placement_edge(const region_input& input, refusal_detail& refusal) {
    if (!placement_edge_overflows(wrap_multiply(input.requested.rx, region_edge),
                                  wrap_multiply(input.requested.rz, region_edge)))
        return KHAOZ_OK;
    if (input.bytes.size() > file_limits::mib) {
        const auto budget = check_json_budget({manifest_input_tag::original, input.bytes, input.source_name}, refusal);
        if (budget != KHAOZ_OK) {
            refusal.rx = input.requested.rx;
            refusal.rz = input.requested.rz;
            return budget;
        }
    }
    bool objects = false, markers = false;
    try {
        const bool parsed = json::reader::read(input.bytes, [&](const fp::FpScope&, node root) {
            if (root.kind() != value_kind::object)
                return;
            member{root}.members([&](std::string_view key, const member& field) {
                if (key == "objects" || key == "markers") {
                    const auto placements = field.value;
                    const bool present = placements.kind() == value_kind::array && placements.size() != 0 &&
                                         placements.at(0).kind() == value_kind::object;
                    (key == "objects" ? objects : markers) = present;
                }
            });
        });
        if (parsed && (objects || markers)) {
            refusal.untyped = refusal_detail::untyped_failure::invalid_operation;
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
    } catch (const json::invalid_text&) {
        return KHAOZ_OK;
    }
    return KHAOZ_OK;
}

khaoz_status decode_region_body(const fp::FpScope&, const region_input& input, i32 planes, region_block& result,
                                refusal_detail& refusal) {
    result = {};
    refusal = {};
    if (planes < 1 && !input.disk_limits)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const validation check{input, planes, refusal};
    bool accepted = false;
    const auto bind = [&] {
        try {
            return json::reader::read(input.bytes, [&](const fp::FpScope&, node root) {
                if (root.kind() == value_kind::null) {
                    check.fail(KHAOZ_TILES_REASON_REGION_FILE_EMPTY);
                    return;
                }
                region_dto dto;
                member{root}.read(dto, input.disk_limits);
                accepted = check.materialize(dto, result);
            });
        } catch (const malformed&) {
            return false;
        } catch (const json::invalid_text&) {
            return false;
        }
    };
    try {
        if (!bind()) {
            check.fail(KHAOZ_TILES_REASON_REGION_JSON_MALFORMED);
            refusal.cause = manifest_cause::json;
            refusal.field = region_failure_path(input.bytes).value_or("$");
        }
    } catch (const std::length_error&) {
        // The file is sound, but no block can hold its rows.
        return KHAOZ_ERROR_UNSUPPORTED;
    }
    return accepted ? KHAOZ_OK : KHAOZ_ERROR_INVALID_ARGUMENT;
}

} // namespace khaoz::worlddata::tiles
