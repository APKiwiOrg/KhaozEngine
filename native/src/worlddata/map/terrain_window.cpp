#include "terrain_window.hpp"

#include "common/fp_scope.hpp"
#include "paint_clip.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <map>
#include <new>
#include <ranges>
#include <span>
#include <stdexcept>
#include <tuple>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

struct region_row {
    terrain_face_key face;
    const paint_region* region;
    std::size_t position;
};

std::pmr::vector<region_row> ordered_regions(std::span<const paint_region_set> paint,
                                             std::pmr::memory_resource& memory) {
    std::pmr::vector<region_row> rows(&memory);
    for (const auto& set : paint)
        for (const auto& region : set.regions)
            rows.push_back({{set.target, patch_key_view{set.target, region.slot_x, region.slot_z}, region.primitive,
                             region.parent, region.child, boundary_side::front},
                            &region,
                            rows.size()});
    std::ranges::sort(rows, [](const auto& first, const auto& last) {
        return std::tie(first.face, first.position) < std::tie(last.face, last.position);
    });
    return rows;
}

struct group_key {
    terrain_sheet sheet;
    submission_anchor anchor;

    [[nodiscard]] bool operator<(const group_key& other) const noexcept {
        return std::tie(sheet, anchor.x, anchor.y, anchor.z) <
               std::tie(other.sheet, other.anchor.x, other.anchor.y, other.anchor.z);
    }
};

class part_stamp {
  public:
    void integer(std::uint64_t input) {
        std::array<std::byte, 8> bytes;
        for (auto& value : bytes) {
            value = static_cast<std::byte>(input & 0xffU);
            input >>= 8U;
        }
        stream_.append(bytes);
    }

    void text(std::string_view input) {
        integer(input.size());
        stream_.append(std::as_bytes(std::span{input}));
    }

    void face(const terrain_face_key& key) {
        text(key.owner);
        integer(key.patch.has_value());
        if (key.patch) {
            text(key.patch->surface_id);
            integer(static_cast<std::uint64_t>(key.patch->slot_x));
            integer(static_cast<std::uint64_t>(key.patch->slot_z));
        }
        integer(static_cast<std::uint64_t>(key.primitive));
        integer(key.parent);
        integer(key.child);
        integer(static_cast<std::uint8_t>(key.side));
    }

    void floats(float3 value) {
        integer(std::bit_cast<std::uint32_t>(value.x));
        integer(std::bit_cast<std::uint32_t>(value.y));
        integer(std::bit_cast<std::uint32_t>(value.z));
    }

    void append(digest256 value) { stream_.append(value); }

    void exact(exact_value value) {
        integer(static_cast<std::uint64_t>(value.numerator()));
        integer(static_cast<std::uint64_t>(value.denominator()));
    }

    [[nodiscard]] digest256 digest() const { return stream_.digest(); }

  private:
    sha256_stream stream_;
};

digest256 content_stamp(const terrain_mesh_rows& rows, const group_key& key) {
    part_stamp stamp;
    stamp.text("kemap/terrain-window/1");
    stamp.integer(static_cast<std::uint64_t>(key.anchor.x));
    stamp.integer(static_cast<std::uint64_t>(key.anchor.y));
    stamp.integer(static_cast<std::uint64_t>(key.anchor.z));
    stamp.integer(rows.vertices.size());
    for (const auto& vertex : rows.vertices) {
        stamp.floats(vertex.position);
        stamp.floats(vertex.normal);
        stamp.integer(std::bit_cast<std::uint32_t>(vertex.blend));
    }
    stamp.integer(rows.indices.size());
    for (auto index : rows.indices)
        stamp.integer(index);
    stamp.integer(rows.triangles.size());
    for (const auto& face : rows.triangles) {
        stamp.face(face.face);
        stamp.integer(face.underlay);
        stamp.integer(face.overlay);
    }
    return stamp.digest();
}

std::pmr::vector<digest256> outline_stamps(const terrain_outlines& outlines, std::pmr::memory_resource& memory) {
    std::pmr::vector<digest256> result(&memory);
    result.reserve(outlines.edges.size());
    for (const auto& edges : outlines.edges) {
        part_stamp stamp;
        stamp.integer(edges.size());
        for (const auto& edge : edges) {
            stamp.exact(edge.a.x);
            stamp.exact(edge.a.z);
            stamp.exact(edge.b.x);
            stamp.exact(edge.b.z);
        }
        result.push_back(stamp.digest());
    }
    return result;
}

digest256 dependency_stamp(const map_effective_view& view, std::span<const terrain_mesh_input> inputs,
                           const terrain_outlines& outlines, std::span<const digest256> outline_hashes) {
    part_stamp stamp;
    stamp.text("kemap/terrain-dependencies/1");
    stamp.integer(inputs.size());
    for (const auto& input : inputs) {
        const auto& key = input.face->key;
        stamp.face(key);
        if (key.patch) {
            const auto* read = view.read(*key.patch);
            stamp.text(read == nullptr ? std::string_view{} : read->digest);
        } else {
            const auto* witness = view.record_witness(key.owner);
            const auto* read = witness == nullptr ? nullptr : view.read(witness->reference.anchor);
            stamp.text(read == nullptr ? std::string_view{} : read->digest);
        }
        stamp.integer(input.partition.paint.underlay);
        stamp.integer(input.partition.paint.overlay);
        stamp.integer(input.partition.paint.overlay_covers);
        stamp.integer(input.partition.paint.feather);
        stamp.integer(input.partition.polygon.size());
        for (const auto& point : input.partition.polygon) {
            stamp.exact(point.x);
            stamp.exact(point.y);
            stamp.exact(point.z);
        }
        if (terrain_needs_feather(input.partition.paint)) {
            const auto outline = outlines.find(terrain_feather_key(input.partition));
            if (outline)
                stamp.append(outline_hashes[*outline]);
        }
    }
    return stamp.digest();
}

class optional_indices {
  public:
    optional_indices(const terrain_outlines& outlines, std::pmr::memory_resource& memory)
        : outlines_(outlines), indices_(outlines.edges.size(), &memory),
          attempted_(outlines.edges.size(), false, &memory) {}

    void make_room(std::uint64_t required, std::uint64_t remaining) {
        if (bytes_ == 0 || required <= remaining - bytes_)
            return;
        indices_.clear();
        attempted_.clear();
        active_ = false;
        bytes_ = 0;
    }

    void prepare(const fp::FpScope& scope, std::span<const terrain_mesh_input> group, std::uint64_t remaining,
                 std::pmr::memory_resource& memory) {
        if (!active_)
            return;
        for (const auto& input : group) {
            if (!terrain_needs_feather(input.partition.paint))
                continue;
            const auto index = outlines_.find(terrain_feather_key(input.partition));
            if (!index || attempted_[*index])
                continue;
            attempted_[*index] = true;
            auto built = terrain_feather_index::create(scope, outlines_.edges[*index], remaining - bytes_, memory);
            if (built) {
                bytes_ += built->bytes();
                indices_[*index].emplace(std::move(*built));
            }
        }
    }

    [[nodiscard]] std::uint64_t bytes() const noexcept { return bytes_; }
    [[nodiscard]] std::span<const std::optional<terrain_feather_index>> rows() const noexcept { return indices_; }

  private:
    const terrain_outlines& outlines_;
    std::pmr::vector<std::optional<terrain_feather_index>> indices_;
    std::pmr::vector<bool> attempted_;
    std::uint64_t bytes_ = 0;
    bool active_ = true;
};

std::array<double, 6> part_bounds(std::span<const terrain_vertex> vertices, submission_anchor anchor) {
    const auto first = vertices.front().position;
    auto minimum = first, maximum = first;
    for (const auto& vertex : vertices) {
        const auto point = vertex.position;
        minimum = {std::min(minimum.x, point.x), std::min(minimum.y, point.y), std::min(minimum.z, point.z)};
        maximum = {std::max(maximum.x, point.x), std::max(maximum.y, point.y), std::max(maximum.z, point.z)};
    }
    return {static_cast<double>(anchor.x) + minimum.x, static_cast<double>(anchor.y) + minimum.y,
            static_cast<double>(anchor.z) + minimum.z, static_cast<double>(anchor.x) + maximum.x,
            static_cast<double>(anchor.y) + maximum.y, static_cast<double>(anchor.z) + maximum.z};
}

} // namespace

terrain_window_input_result prepare_terrain_window(const map_effective_view& view,
                                                   std::span<const paint_region_set> paint, terrain_allowance limits,
                                                   std::pmr::memory_resource& memory) noexcept {
    try {
        auto canonical =
            terrain_value(capture_terrain(view, limits, true, memory), refusal(reason::geometry_not_representable));
        auto retained = canonical.retained_bytes;
        auto peak = canonical.peak_bytes;
        const auto rows = ordered_regions(paint, memory);
        std::pmr::vector<terrain_covered_face> coverage(&memory);
        std::pmr::vector<const paint_region*> matching(&memory);
        for (std::size_t index = 0; index < canonical.rows.size(); ++index) {
            const auto& face = canonical.rows[index];
            const auto range = std::ranges::equal_range(rows, face.key, {}, &region_row::face);
            matching.clear();
            terrain_allowance local = limits;
            local.existing_bytes = retained;
            terrain_admission admission(local);
            admission.reserve(16U * static_cast<std::uint64_t>(range.size()));
            for (const auto& row : range)
                matching.push_back(row.region);
            const auto wall = face.role == terrain_face_role::wall;
            auto result = terrain_value(
                partition_terrain({face.triangle, face.paint, matching, wall}, {limits.bytes, retained}, memory),
                refusal(reason::geometry_not_representable));
            for (auto& partition : result.rows)
                coverage.push_back({index, std::move(partition)});
            retained += result.retained_bytes;
            peak = std::max(peak, result.peak_bytes);
        }
        return terrain_window_input{&view, std::move(canonical), std::move(coverage), retained, peak};
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::geometry_not_representable);
    }
}

terrain_window_result mesh_terrain_window(const terrain_window_input& input, terrain_allowance limits,
                                          std::pmr::memory_resource& memory) noexcept {
    try {
        const auto& view = *input.acquired;
        limits.existing_faces = input.canonical.prepared_faces;
        if (limits.existing_bytes > limits.bytes || input.retained_bytes > limits.bytes - limits.existing_bytes) {
            terrain_admission too_small(limits);
            too_small.reserve(input.retained_bytes);
        }
        limits.existing_bytes += input.retained_bytes;
        terrain_admission admission(limits);
        const fp::FpScope scope;
        std::pmr::vector<terrain_coverage_view> outlines_input(&memory);
        std::pmr::vector<terrain_mesh_input> ordered(&memory);
        outlines_input.reserve(input.coverage.size());
        ordered.reserve(input.coverage.size());
        for (const auto& row : input.coverage) {
            const auto& face = input.canonical.rows[row.canonical];
            const auto& coverage = row.partition;
            const terrain_coverage_view part{face.key, coverage.material, coverage.polygon};
            outlines_input.push_back(part);
            ordered.push_back({&face, part});
        }
        static_cast<void>(admit_terrain_mesh(scope, ordered, admission, memory));
        const auto before_outlines = admission.bytes();
        const auto outlines = build_terrain_outlines(scope, view, outlines_input, admission, memory);
        const auto outlines_bytes = admission.bytes() - before_outlines;

        std::pmr::map<group_key, std::size_t> lookup(&memory);
        std::pmr::vector<group_key> keys(&memory);
        std::pmr::vector<std::pmr::vector<terrain_mesh_input>> groups(&memory);
        for (const auto& in : ordered) {
            if (terrain_base_material(in.partition.paint) == 0)
                continue;
            const group_key key{in.partition.sheet(), in.face->anchor};
            const auto [row, added] = lookup.try_emplace(key, keys.size());
            if (added) {
                keys.push_back(key);
                groups.emplace_back();
            }
            groups[row->second].push_back(in);
        }
        terrain_window_mesh result{{std::pmr::vector<terrain_vertex>(&memory), std::pmr::vector<std::uint32_t>(&memory),
                                    std::pmr::vector<terrain_triangle_row>(&memory)},
                                   std::pmr::vector<terrain_window_part>(&memory),
                                   0,
                                   0,
                                   0};
        const auto outline_hashes = outline_stamps(outlines, memory);
        optional_indices optional(outlines, memory);
        std::uint64_t optional_peak = 0;
        constexpr auto vertex_row_bytes = sizeof(terrain_vertex) + sizeof(std::uint32_t);
        constexpr auto triangle_rows_bytes = 3U * vertex_row_bytes + sizeof(terrain_triangle_row);
        constexpr auto grid_vertex_bytes = 4U * sizeof(terrain_vertex);
        for (std::size_t slot = 0; slot < keys.size(); ++slot) {
            const auto& key = keys[slot];
            const auto start = admission.bytes();
            const auto triangles = count_terrain_triangles(scope, groups[slot], memory);
            constexpr auto workspace_stride = 2U * triangle_rows_bytes + grid_vertex_bytes;
            const auto bytes = sizeof(terrain_window_part) + workspace_stride * triangles;
            optional.make_room(bytes, limits.bytes - admission.bytes());
            admission.reserve(bytes);
            optional.prepare(scope, groups[slot], limits.bytes - admission.bytes(), memory);
            optional_peak = std::max(optional_peak, admission.bytes() + optional.bytes());
            const auto mesh =
                build_terrain_mesh(scope, groups[slot], key.anchor, outlines, optional.rows(), triangles, memory);
            if (mesh.triangles.empty()) {
                admission.complete(start, 0);
                continue;
            }
            const auto bounds = part_bounds(mesh.vertices, key.anchor);
            result.parts.push_back({key.sheet, key.anchor, bounds, result.mesh.vertices.size(), mesh.vertices.size(),
                                    result.mesh.triangles.size(), mesh.triangles.size(), content_stamp(mesh, key),
                                    dependency_stamp(view, groups[slot], outlines, outline_hashes)});
            result.mesh.vertices.insert(result.mesh.vertices.end(), mesh.vertices.begin(), mesh.vertices.end());
            result.mesh.indices.insert(result.mesh.indices.end(), mesh.indices.begin(), mesh.indices.end());
            result.mesh.triangles.insert(result.mesh.triangles.end(), mesh.triangles.begin(), mesh.triangles.end());
            admission.complete(start, sizeof(terrain_window_part) + triangle_rows_bytes * mesh.triangles.size());
        }
        admission.release(outlines_bytes);
        result.retained_bytes = admission.bytes();
        result.peak_bytes = std::max({input.peak_bytes, admission.peak(), optional_peak});
        result.prepared_faces = admission.faces();
        return result;
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (const paint::precision_error&) {
        return refusal(reason::geometry_not_representable);
    } catch (const not_exact&) {
        return refusal(reason::geometry_not_representable);
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::geometry_not_representable);
    }
}

} // namespace khaoz::worlddata::map
