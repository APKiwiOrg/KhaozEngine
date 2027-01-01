#include "folder_shapes.hpp"

#include "ground_topology.hpp"
#include "map_json.hpp"
#include "refusal_error.hpp"

#include "../common/base64.hpp"
#include "../json/token_reader.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <span>
#include <string>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

constexpr std::size_t cell_bytes = 8;
constexpr std::uint8_t indoor_flag = 2, blocked_flag = 1, legacy_bridge_flag = 4, no_draw_flag = 8, feather_flag = 16;

template <typename Keep> void write_members(form_writer& out, std::string_view row, Keep keep) {
    const canonical_object object(row);
    std::vector<form_writer::member> kept;
    kept.reserve(object.members().size());
    for (const auto& member : object.members())
        if (keep(member.name))
            kept.push_back({member.name, [&out, &member] { out.encoded(member.value); }});
    out.object(std::move(kept));
}

void write_or_null(form_writer& out, const canonical_object& row, std::string_view name) {
    if (const auto value = row.find(name))
        out.encoded(*value);
    else
        out.null();
}

std::vector<std::byte> bytes_of(const canonical_object& row, std::string_view name) {
    std::vector<std::byte> bytes;
    if (!decode_base64(canonical_inside(row.at(name)), bytes))
        throw json::read_error{};
    return bytes;
}

std::int32_t integer_of(const canonical_object& row, std::string_view name) {
    std::int32_t value = 0;
    if (!parse_integer(row.at(name), value))
        throw json::read_error{};
    return value;
}

std::string quoted_base64(std::span<const std::byte> bytes) {
    std::string text;
    text.reserve(bytes.size() / 3 * 4 + 6);
    text.push_back('"');
    append_base64(text, bytes);
    text.push_back('"');
    return text;
}

std::uint32_t byte_at(std::span<const std::byte> bytes, std::size_t at) noexcept {
    return std::to_integer<std::uint32_t>(bytes[at]);
}

/// The window of a patch with its three byte lists, whose lengths fit the window.
struct patch_cells {
    explicit patch_cells(const canonical_object& patch)
        : width(integer_of(patch, "width")), depth(integer_of(patch, "depth")), heights(bytes_of(patch, "heights")),
          cells(bytes_of(patch, "cells")), presence(bytes_of(patch, "presence")) {
        constexpr std::int32_t slot = 64;
        if (width < 1 || depth < 1 || width > slot || depth > slot || cells.size() != count() * cell_bytes ||
            heights.size() != columns() * (static_cast<std::size_t>(depth) + 1) * 4 || presence.size() * 8 < count())
            throw json::read_error{};
    }

    [[nodiscard]] std::size_t count() const noexcept {
        return static_cast<std::size_t>(width) * static_cast<std::size_t>(depth);
    }
    [[nodiscard]] std::size_t columns() const noexcept { return static_cast<std::size_t>(width) + 1; }
    [[nodiscard]] bool present(std::size_t cell) const noexcept {
        return (byte_at(presence, cell / 8) >> (cell % 8) & 1U) != 0;
    }
    [[nodiscard]] std::int32_t height(std::size_t corner) const noexcept {
        const auto at = corner * 4;
        return static_cast<std::int32_t>(byte_at(heights, at) | byte_at(heights, at + 1) << 8U |
                                         byte_at(heights, at + 2) << 16U | byte_at(heights, at + 3) << 24U);
    }

    std::int32_t width;
    std::int32_t depth;
    std::vector<std::byte> heights;
    std::vector<std::byte> cells;
    std::vector<std::byte> presence;
};

std::uint32_t cell_facts(const patch_cells& patch, std::size_t cell) {
    const auto at = cell * cell_bytes;
    const auto read = [&](std::size_t offset) { return byte_at(patch.cells, at + offset); };
    const bool underlay = (read(0) | read(1)) != 0, overlay = (read(2) | read(3)) != 0;
    const auto cut = read(4), rotation = read(5), flags = read(6), topology = read(7);
    const auto width = static_cast<std::size_t>(patch.width);
    const auto south = cell / width * patch.columns() + cell % width, north = south + patch.columns();
    const auto split = split_sw_ne(
        {patch.height(south), patch.height(south + 1), patch.height(north), patch.height(north + 1)},
        {static_cast<std::uint8_t>(cut), static_cast<std::uint8_t>(rotation), static_cast<std::uint8_t>(topology)});
    if (const auto* bad = std::get_if<refusal>(&split))
        reject(*bad);
    const auto bit = [](bool value, std::uint32_t place) { return static_cast<std::uint32_t>(value) << place; };
    // A quarter and a three quarter cut have the same triangles, so both give the same bits.
    const auto corner = cut >= 2 && overlay ? rotation + 1 : 0U;
    return bit(std::get<bool>(split), 0) | corner << 1U | bit(!underlay, 4) | bit((flags & no_draw_flag) != 0, 5) |
           bit((flags & blocked_flag) != 0, 6) | bit((flags & indoor_flag) != 0, 7) |
           bit((flags & legacy_bridge_flag) != 0, 8);
}

void write_window(form_writer& out, const canonical_object& patch) {
    write_patch_key(out, patch);
    for (const auto* name : {"cellMinX", "cellMinZ", "width", "depth", "presence"})
        out.encoded(patch.at(name));
}

void write_records(form_writer& out, const canonical_object& patch) {
    for (const auto record : canonical_elements(patch.at("records")))
        write_record_shape(out, record);
}

void write_surface_shape(form_writer& out, const canonical_object& child) {
    const canonical_elements patches(child.at("patches"));
    out.array([&] {
        write_members(out, child.at("surface"), [](std::string_view name) { return name != "semanticSha256"; });
        out.array([&] {
            for (const auto patch : patches)
                write_ground_row(out, canonical_object(patch));
        });
        out.array([&] {
            for (const auto patch : patches)
                write_records(out, canonical_object(patch));
        });
    });
}

bool has_shape(std::string_view kind) noexcept {
    constexpr std::array<std::string_view, 6> kinds{"\"Placement\"", "\"Record\"",      "\"Surface\"",
                                                    "\"WaterBody\"", "\"WaterMedium\"", "\"Storey\""};
    return names_contain(kinds, kind);
}

void write_child_cells(form_writer& out, const canonical_object& child) {
    const auto kind = child.at("type");
    out.encoded(kind);
    out.encoded(canonical_object(child.at("key")).at("key"));
    out.encoded(child.at("localTransform"));
    if (kind == "\"Placement\"") {
        write_placement_shape(out, child.at("value"));
    } else if (kind == "\"Record\"") {
        out.array([&] {
            out.encoded(child.at("anchor"));
            write_record_shape(out, child.at("value"));
        });
    } else if (kind == "\"Surface\"") {
        write_surface_shape(out, child);
    } else if (kind == "\"WaterBody\"") {
        write_water_shape(out, child.at("value"));
    } else if (kind == "\"WaterMedium\"") {
        out.encoded(child.at("value"));
    } else {
        out.null();
    }
}

void write_change(form_writer& out, const canonical_object& change) {
    const canonical_object child(change.at("child"));
    const auto type = change.at("type"), kind = child.at("kind");
    if (!has_shape(kind))
        return;
    const auto present = [&](std::string_view name) {
        const auto value = change.find(name);
        return value && *value != "null";
    };
    const bool placement = type == "\"Placement\"";
    if (placement && !present("transform") && !present("assetId"))
        return;
    out.array([&] {
        out.encoded(type);
        if (type == "\"Add\"" || type == "\"Replace\"") {
            write_child_cells(out, canonical_object(change.at("value")));
            return;
        }
        out.encoded(kind);
        out.encoded(child.at("key"));
        if (placement || type == "\"Transform\"")
            write_or_null(out, change, "transform");
        if (placement)
            write_or_null(out, change, "assetId");
    });
}

} // namespace

void write_placement_shape(form_writer& out, std::string_view placement) {
    constexpr std::array<std::string_view, 8> names{"id", "x", "z", "y", "yaw", "scale", "supportBinding", "assetId"};
    write_members(out, placement, [&](std::string_view name) { return names_contain(names, name); });
}

void write_water_shape(form_writer& out, std::string_view body) {
    constexpr std::array<std::string_view, 5> names{"id", "surfaceY", "medium", "domain", "covers"};
    write_members(out, body, [&](std::string_view name) { return names_contain(names, name); });
}

void write_record_shape(form_writer& out, std::string_view record) {
    write_members(out, record, [](std::string_view name) { return name != "materialId"; });
}

void write_instance_shape(form_writer& out, const canonical_object& instance) {
    out.array([&] {
        for (const auto* name : {"id", "resourceId", "transform"})
            out.encoded(instance.at(name));
        write_or_null(out, instance, "parentSpace");
        out.array([&] {
            for (const auto entry : canonical_elements(canonical_object(instance.at("bindings")).at("entries"))) {
                const canonical_object binding(entry);
                if (binding.is_true("removed"))
                    continue;
                const canonical_object child(binding.at("child"));
                out.array([&] {
                    out.encoded(child.at("kind"));
                    out.encoded(child.at("key"));
                    out.encoded(binding.at("worldId"));
                });
            }
        });
        out.array([&] {
            for (const auto change : canonical_elements(instance.at("overrides")))
                write_change(out, canonical_object(change));
        });
    });
}

void write_pose_row(form_writer& out, const canonical_object& transform) {
    out.array([&] {
        for (const auto* name : {"kind", "ownerId", "transform"})
            out.encoded(transform.at(name));
    });
}

void write_attachment_row(form_writer& out, const canonical_object& attachment) {
    out.array([&] {
        for (const auto* name : {"placementId", "resourceId", "resourceSha256"})
            out.encoded(attachment.at(name));
        out.boolean(attachment.is_true("retired"));
        out.array([&] {
            for (const auto entry : canonical_elements(attachment.at("children"))) {
                const canonical_object child(entry);
                const canonical_object key(child.at("localChild"));
                out.array([&] {
                    out.encoded(key.at("kind"));
                    out.encoded(key.at("key"));
                    out.encoded(child.at("worldId"));
                    write_or_null(out, child, "anchor");
                    out.encoded(child.at("ownerLocalPose"));
                });
            }
        });
    });
}

void write_patch_key(form_writer& out, const canonical_object& patch) {
    const canonical_object key(patch.at("key"));
    for (const auto* name : {"surfaceId", "slotX", "slotZ"})
        out.encoded(key.at(name));
}

void write_ground_row(form_writer& out, const canonical_object& patch) {
    const patch_cells cells(patch);
    std::vector<std::byte> facts;
    facts.reserve(cells.count() * 2);
    for (std::size_t cell = 0; cell < cells.count(); ++cell) {
        const auto bits = cells.present(cell) ? cell_facts(cells, cell) : 0U;
        facts.push_back(static_cast<std::byte>(bits & 0xffU));
        facts.push_back(static_cast<std::byte>(bits >> 8U));
    }
    out.array([&] {
        write_window(out, patch);
        out.encoded(patch.at("heights"));
        out.encoded(quoted_base64(facts));
        out.encoded(patch.at("cornerDependencies"));
        out.encoded(patch.at("edgeSubdivisions"));
    });
}

void write_paint_row(form_writer& out, const canonical_object& patch, bool paints) {
    patch_cells cells(patch);
    const auto kept = paints ? feather_flag | no_draw_flag : feather_flag;
    for (std::size_t at = 0; at < cells.cells.size(); at += cell_bytes) {
        cells.cells[at + 6] &= static_cast<std::byte>(kept);
        cells.cells[at + 7] = std::byte{0};
    }
    out.array([&] {
        write_window(out, patch);
        out.encoded(quoted_base64(cells.cells));
    });
}

bool write_child_shape(form_writer& out, std::string_view child) {
    const canonical_object row(child);
    if (!has_shape(row.at("type")))
        return false;
    out.array([&] { write_child_cells(out, row); });
    return true;
}

} // namespace khaoz::worlddata::map
