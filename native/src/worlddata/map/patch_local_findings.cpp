#include "patch_read.hpp"

#include <bitset>

namespace khaoz::worlddata::map {
namespace {

using enum refusal_reason;
using enum local_patch_field;
constexpr std::uint8_t invalid_resolution = 2;
constexpr std::size_t slot_size = 64;

void check_cells(const surface_patch_view& patch, std::vector<local_patch_issue>& findings) {
    for (std::size_t i = 0; i < patch.cells.size(); ++i) {
        const auto cell = patch.cells[i];
        const auto index = static_cast<std::int32_t>(i);
        if (cell.rotation > 3)
            findings.push_back({value_outside_range, rotation, index, 0, 0, cell.rotation});
        if (cell.flags > 31)
            findings.push_back({schema_enum_unsupported, flags, index, 0, 0, cell.flags});
        if (cell.cut > 3)
            findings.push_back({schema_enum_unsupported, cut, index, 0, 0, cell.cut});
        if (cell.topology > 2)
            findings.push_back({schema_enum_unsupported, topology, index, 0, 0, cell.topology});
    }
    const auto tail = patch.cells.size() % 64;
    if (tail != 0 && (patch.presence.back() >> tail) != 0)
        findings.push_back(
            {surface_presence_padding_nonzero, presence, static_cast<std::int32_t>(patch.presence.size() - 1)});
}

void check_corners(const surface_patch_view& patch, std::vector<local_patch_issue>& findings) {
    std::bitset<(slot_size + 1) * (slot_size + 1)> used;
    const auto width = patch.rectangle.width;
    const auto depth = patch.rectangle.depth;
    for (std::size_t i = 0; i < patch.corner_dependencies.size(); ++i) {
        const auto& dep = patch.corner_dependencies[i];
        const auto bad_x = dep.x < 0 || dep.x > width;
        const auto bad_z = dep.z < 0 || dep.z > depth;
        if (bad_x || bad_z) {
            findings.push_back({surface_address_out_of_patch, bad_x ? corner_x : corner_z, static_cast<std::int32_t>(i),
                                dep.x, dep.z, bad_x ? dep.x : dep.z});
            continue;
        }
        const auto index =
            static_cast<std::size_t>(dep.z) * (static_cast<std::size_t>(width) + 1) + static_cast<std::size_t>(dep.x);
        if (used[index])
            findings.push_back({identity_duplicate, corner, static_cast<std::int32_t>(i), dep.x, dep.z});
        used[index] = true;
    }
}

bool present(const surface_patch_view& patch, std::int32_t x, std::int32_t z) noexcept {
    const auto i =
        static_cast<std::size_t>(z) * static_cast<std::size_t>(patch.rectangle.width) + static_cast<std::size_t>(x);
    return (patch.presence[i / 64] & (std::uint64_t{1} << (i % 64))) != 0;
}

void check_edges(const surface_patch_view& patch, std::vector<local_patch_issue>& findings) {
    std::bitset<slot_size * slot_size * 4> used;
    const auto width = patch.rectangle.width;
    const auto depth = patch.rectangle.depth;
    constexpr std::int32_t step_x[] = {0, 1, 0, -1};
    constexpr std::int32_t step_z[] = {-1, 0, 1, 0};
    for (std::size_t i = 0; i < patch.edge_subdivisions.size(); ++i) {
        const auto& item = patch.edge_subdivisions[i];
        auto add = [&](refusal_reason reason, local_patch_field field, std::int32_t scalar = 0) {
            findings.push_back({reason, field, static_cast<std::int32_t>(i), item.x, item.z, scalar, item.edge});
        };
        const auto bad_x = item.x < 0 || item.x >= width;
        const auto bad_z = item.z < 0 || item.z >= depth;
        if (bad_x || bad_z) {
            add(surface_address_out_of_patch, bad_x ? cell_x : cell_z, bad_x ? item.x : item.z);
            continue;
        }
        if (item.edge > 3) {
            add(schema_enum_unsupported, edge_value, item.edge);
            continue;
        }
        if (item.segments < 2 || item.segments > 64)
            add(value_outside_range, segments, item.segments);
        const auto index =
            (static_cast<std::size_t>(item.z) * static_cast<std::size_t>(width) + static_cast<std::size_t>(item.x)) *
                4 +
            item.edge;
        if (used[index])
            add(identity_duplicate, edge);
        used[index] = true;
        if (!present(patch, item.x, item.z))
            add(surface_subdivision_absent_cell, edge);
        const auto x = item.x + step_x[item.edge];
        const auto z = item.z + step_z[item.edge];
        if (x >= 0 && x < width && z >= 0 && z < depth && present(patch, x, z))
            add(surface_subdivision_interior_edge, edge);
    }
}

refusal_text indexed_path(std::string_view name, std::int32_t index, std::string_view suffix = {}) noexcept {
    std::array<char, 64> text{};
    auto* cursor = std::copy(name.begin(), name.end(), text.data());
    *cursor++ = '[';
    cursor = std::to_chars(cursor, text.data() + text.size(), index).ptr;
    *cursor++ = ']';
    cursor = std::copy(suffix.begin(), suffix.end(), cursor);
    return std::string_view(text.data(), static_cast<std::size_t>(cursor - text.data()));
}

} // namespace

patch_findings::patch_findings(patch_key_view key, const patch_rectangle& rectangle,
                               std::vector<local_patch_issue> issues) noexcept
    : key_(key), width_(rectangle.width), depth_(rectangle.depth), issues_(std::move(issues)) {}

std::optional<refusal> patch_findings::at(std::size_t index) const noexcept {
    if (index >= issues_.size())
        return std::nullopt;
    const auto& item = issues_[index];
    auto error = refusal(item.reason).patch(key_).index(item.index);
    switch (item.field) {
    case rotation:
        return error.field_path(indexed_path("Cells", item.index, ".Rotation"))
            .resolution_status(invalid_resolution)
            .actual_integer(item.scalar)
            .minimum_integer(0)
            .maximum_integer(3);
    case flags:
        return error.field_path(indexed_path("Cells", item.index, ".Flags"))
            .resolution_status(invalid_resolution)
            .actual_integer(item.scalar)
            .enum_type("MapCellFlags");
    case cut:
        return error.field_path(indexed_path("Cells", item.index, ".Cut"))
            .resolution_status(invalid_resolution)
            .actual_integer(item.scalar)
            .enum_type("MapOverlayCut");
    case topology:
        return error.field_path(indexed_path("Cells", item.index, ".Topology"))
            .resolution_status(invalid_resolution)
            .actual_integer(item.scalar)
            .enum_type("MapCellTopology");
    case presence:
        return error.field_path("Presence");
    case corner:
        return error.field_path(indexed_path("CornerDependencies", item.index)).cell_x(item.x).cell_z(item.z);
    case corner_x:
    case corner_z: {
        const auto is_x = item.field == corner_x;
        return error.field_path(indexed_path("CornerDependencies", item.index, is_x ? ".CornerX" : ".CornerZ"))
            .cell_x(item.x)
            .cell_z(item.z)
            .resolution_status(invalid_resolution)
            .actual_integer(item.scalar)
            .minimum_integer(0)
            .maximum_integer(is_x ? width_ : depth_)
            .width(width_)
            .depth(depth_);
    }
    case cell_x:
    case cell_z: {
        const auto is_x = item.field == cell_x;
        return error.field_path(indexed_path("EdgeSubdivisions", item.index, is_x ? ".CellX" : ".CellZ"))
            .cell_x(item.x)
            .cell_z(item.z)
            .edge(item.edge)
            .resolution_status(invalid_resolution)
            .actual_integer(item.scalar)
            .minimum_integer(0)
            .maximum_integer((is_x ? width_ : depth_) - 1)
            .width(width_)
            .depth(depth_);
    }
    case edge_value:
        return error.field_path(indexed_path("EdgeSubdivisions", item.index, ".Edge"))
            .cell_x(item.x)
            .cell_z(item.z)
            .edge(item.edge)
            .resolution_status(invalid_resolution)
            .actual_integer(item.scalar)
            .enum_type("MapCellEdge")
            .width(width_)
            .depth(depth_);
    case segments:
        return error.field_path(indexed_path("EdgeSubdivisions", item.index, ".Segments"))
            .cell_x(item.x)
            .cell_z(item.z)
            .edge(item.edge)
            .actual_integer(item.scalar)
            .minimum_integer(2)
            .maximum_integer(64);
    case edge:
        return error.field_path(indexed_path("EdgeSubdivisions", item.index))
            .cell_x(item.x)
            .cell_z(item.z)
            .edge(item.edge);
    }
    return error;
}

patch_findings patch_wire::local_findings(const surface_patch_view& patch) {
    std::vector<local_patch_issue> issues;
    check_cells(patch, issues);
    if (issues.empty()) {
        check_corners(patch, issues);
        check_edges(patch, issues);
    }
    return {patch.key, patch.rectangle, std::move(issues)};
}

} // namespace khaoz::worlddata::map
