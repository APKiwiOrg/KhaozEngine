#include "terrain_window.hpp"

#include "common/fp_scope.hpp"
#include "paint_clip.hpp"
#include "terrain_byte_sizes.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <new>
#include <ranges>
#include <span>
#include <stdexcept>
#include <tuple>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;
namespace charge = terrain_byte_sizes;
constexpr auto triangle_bytes = 3U * (charge::mesh_vertex + charge::mesh_index) + charge::mesh_provenance;
static_assert(!membership_byte_sizes::release_container_layout || sizeof(terrain_covered_face) <= charge::coverage);
static_assert(sizeof(terrain_window_part) <= charge::part);
static_assert(sizeof(terrain_coverage_view) <= charge::coverage_view);

struct region_row {
    terrain_face_key face;
    const paint_region* region;
    std::size_t position;
};

std::pmr::vector<region_row> ordered_regions(std::span<const paint_region_set> paint,
                                             scene_acquisition_admission::workspace& admission,
                                             std::pmr::memory_resource& memory) {
    static_assert(sizeof(region_row) <= charge::published_region);
    std::size_t count = 0;
    for (const auto& set : paint)
        count += set.regions.size();
    admission.reserve(count * charge::published_region);
    std::pmr::vector<region_row> rows(&memory);
    rows.reserve(count);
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

} // namespace

digest256 terrain_part_content_stamp(const terrain_mesh_rows& rows, submission_anchor anchor) {
    part_stamp stamp;
    stamp.text("kemap/terrain-window/1");
    stamp.integer(static_cast<std::uint64_t>(anchor.x));
    stamp.integer(static_cast<std::uint64_t>(anchor.y));
    stamp.integer(static_cast<std::uint64_t>(anchor.z));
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

std::pmr::vector<digest256> terrain_outline_stamps(const terrain_outlines& outlines,
                                                   std::pmr::memory_resource& memory) {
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

digest256 terrain_part_dependency_stamp(const terrain_window_input& window, terrain_mesh_view inputs,
                                        std::span<const terrain_drawable_row> order, const terrain_outlines& outlines,
                                        std::span<const digest256> outline_hashes) {
    const auto& view = window.acquired;
    part_stamp stamp;
    stamp.text("kemap/terrain-dependencies/2");
    stamp.integer(inputs.size());
    for (std::size_t i = 0; i < inputs.size(); ++i) {
        const auto input = inputs[i];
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
        const auto source = window.coverage[order[i].ordinal].partition.source;
        stamp.integer(source.present);
        if (source.present) {
            stamp.text(source.id);
            stamp.integer(static_cast<std::uint64_t>(source.priority));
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
namespace {

class optional_indices {
  public:
    optional_indices(const terrain_outlines& outlines, const scene_acquisition_admission& scene,
                     scene_acquisition_admission::workspace& required, std::pmr::memory_resource& memory)
        : outlines_(outlines), scene_(scene), admission_(scene.begin()), indices_(&memory), attempted_(&memory) {
        constexpr std::uint64_t slot = 48;
        static_assert(!membership_byte_sizes::release_container_layout ||
                      sizeof(std::optional<terrain_feather_index>) <= slot);
        required.reserve(outlines.edges.size() * (slot + 1U));
        indices_.resize(outlines.edges.size());
        attempted_.resize(outlines.edges.size(), false);
    }

    void discard() {
        indices_.clear();
        attempted_.clear();
        admission_.release(admission_.bytes());
        active_ = false;
    }

    void prepare(const fp::FpScope& scope, terrain_mesh_view group, std::pmr::memory_resource& memory) {
        if (!active_)
            return;
        for (std::size_t i = 0; i < group.size(); ++i) {
            const auto input = group[i];
            if (!terrain_needs_feather(input.partition.paint))
                continue;
            const auto index = outlines_.find(terrain_feather_key(input.partition));
            if (!index || attempted_[*index])
                continue;
            attempted_[*index] = true;
            try {
                auto built = selection_.select(scope, outlines_.edges[*index], terrain_bytes_remaining(scene_), memory,
                                               &admission_);
                if (built)
                    indices_[*index].emplace(std::move(*built));
            } catch (const refusal_error& error) {
                if (error.detail.reason != reason::work_capacity_exceeded)
                    throw;
                discard();
                return;
            }
        }
    }

    [[nodiscard]] std::uint64_t bytes() const noexcept { return admission_.bytes(); }
    [[nodiscard]] std::span<const std::optional<terrain_feather_index>> rows() const noexcept { return indices_; }

  private:
    const terrain_outlines& outlines_;
    const scene_acquisition_admission& scene_;
    scene_acquisition_admission::workspace admission_;
    std::pmr::vector<std::optional<terrain_feather_index>> indices_;
    std::pmr::vector<bool> attempted_;
    terrain_feather_workspace selection_;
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
                                                   std::span<const paint_region_set> paint,
                                                   const scene_acquisition_admission& scene,
                                                   std::pmr::memory_resource& memory) noexcept {
    try {
        auto canonical =
            terrain_value(capture_terrain(view, scene, true, memory), refusal(reason::geometry_not_representable));
        auto admission = scene.begin();
        std::pmr::vector<terrain_covered_face> coverage(&memory);
        {
            auto scratch = admission.subscope();
            const auto regions = ordered_regions(paint, scratch, memory);
            std::size_t maximum = 0;
            for (const auto& face : canonical.rows) {
                const auto range = std::ranges::equal_range(regions, face->key, {}, &region_row::face);
                maximum = std::max(maximum, static_cast<std::size_t>(range.size()));
            }
            scratch.reserve(maximum * charge::reference + canonical.rows.size() * charge::vector);
            std::pmr::vector<const paint_region*> matching(&memory);
            matching.reserve(maximum);
            std::pmr::vector<std::pmr::vector<terrain_partition>> groups(&memory);
            groups.reserve(canonical.rows.size());
            const fp::FpScope scope;
            std::size_t count = 0;
            for (const auto* face : canonical.rows) {
                const auto range = std::ranges::equal_range(regions, face->key, {}, &region_row::face);
                matching.clear();
                for (const auto& row : range)
                    matching.push_back(row.region);
                const auto wall = face->role == terrain_face_role::wall;
                auto rows =
                    partition_terrain_rows(scope, {face->triangle, face->paint, matching, wall}, scratch, memory);
                count += rows.size();
                groups.push_back(std::move(rows));
            }
            admission.reserve(count * charge::coverage);
            std::uint64_t polygons = 0;
            coverage.reserve(count);
            for (std::size_t i = 0; i < groups.size(); ++i)
                for (auto& partition : groups[i]) {
                    polygons += membership_byte_sizes::exact_point * partition.polygon.size();
                    coverage.push_back({i, std::move(partition)});
                }
            scratch.transfer_to(admission, polygons);
        }
        const auto retained = terrain_published_bytes(admission);
        auto ownership = publish_terrain(admission);
        const auto bytes = retained + canonical.retained_bytes;
        return terrain_window_input{{},     std::move(ownership),     view,
                                    &scene, std::move(canonical),     std::move(coverage),
                                    bytes,  scene.counts().peak_bytes};
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (const paint::precision_error&) {
        return refusal(reason::geometry_not_representable);
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::geometry_not_representable);
    }
}

terrain_window_result mesh_terrain_window(const terrain_window_input& input, const scene_acquisition_admission& scene,
                                          std::pmr::memory_resource& memory) noexcept {
    try {
        if (input.admission != &scene)
            return refusal(reason::authored_value_mismatch).field_path("SceneAdmission");
        const auto& view = input.acquired;
        auto admission = scene.begin();
        terrain_window_mesh result{{},
                                   {std::pmr::vector<terrain_vertex>(&memory), std::pmr::vector<std::uint32_t>(&memory),
                                    std::pmr::vector<terrain_triangle_row>(&memory)},
                                   std::pmr::vector<terrain_window_part>(&memory),
                                   0,
                                   0,
                                   0};
        {
            auto workspace = admission.subscope();
            const fp::FpScope scope;
            constexpr auto drawable_bytes = 2U * charge::reference;
            static_assert(sizeof(terrain_drawable_row) <= drawable_bytes);
            // A patch beside the window gives its paint to the fade at a common edge and has no faces here.
            const auto visible = [&](const terrain_covered_face& row) {
                const auto& patch = input.canonical.rows[row.canonical]->key.patch;
                const auto* read = patch ? view.read(*patch) : nullptr;
                return terrain_base_material(row.partition.material) != 0 && !(read && read->aside);
            };
            const auto count = static_cast<std::size_t>(std::ranges::count_if(input.coverage, visible));
            workspace.reserve(count * drawable_bytes);
            std::pmr::vector<terrain_drawable_row> ordered(&memory);
            ordered.reserve(count);
            for (std::size_t i = 0; i < input.coverage.size(); ++i)
                if (visible(input.coverage[i]))
                    ordered.push_back({i, 0});
            const terrain_mesh_view source(input.canonical.rows, input.coverage, ordered);
            const auto total = admit_terrain_mesh(scope, source, workspace, memory, ordered);
            if (total > std::numeric_limits<std::uint32_t>::max() / 3U)
                reject(refusal(reason::work_capacity_exceeded).operation("Terrain.Subdivide"));
            const auto outlines = [&] {
                if (std::ranges::none_of(input.coverage,
                                         [](const auto& row) { return terrain_needs_feather(row.partition.material); }))
                    return terrain_outlines{std::pmr::vector<terrain_outline>(&memory),
                                            std::pmr::vector<terrain_outline_binding>(&memory)};
                auto scratch = workspace.subscope();
                scratch.reserve(input.coverage.size() * charge::coverage_view);
                std::pmr::vector<terrain_coverage_view> rows(&memory);
                rows.reserve(input.coverage.size());
                for (const auto& row : input.coverage)
                    rows.push_back(
                        {input.canonical.rows[row.canonical]->key, row.partition.material, row.partition.polygon});
                return build_terrain_outlines(scope, view, rows, workspace, memory);
            }();

            const auto key_of = [&](const terrain_drawable_row& row) {
                const auto& face = *input.canonical.rows[input.coverage[row.ordinal].canonical];
                return group_key{{face.key.owner, face.key.patch}, face.anchor};
            };
            std::ranges::sort(ordered, [&](const auto& a, const auto& b) {
                const auto first = key_of(a), last = key_of(b);
                if (first < last)
                    return true;
                if (last < first)
                    return false;
                return a.ordinal < b.ordinal;
            });
            struct group_range {
                std::size_t first;
                std::size_t size;
                std::uint64_t triangles;
            };
            constexpr auto range_bytes = 3U * charge::reference;
            static_assert(sizeof(group_range) <= range_bytes);
            const auto group_ranges = [&](auto visit) {
                for (std::size_t first = 0; first < ordered.size();) {
                    const auto key = key_of(ordered[first]);
                    auto last = first + 1;
                    auto triangles = ordered[first].triangles;
                    while (last < ordered.size() && !(key < key_of(ordered[last]))) {
                        triangles += ordered[last].triangles;
                        ++last;
                    }
                    if (triangles != 0)
                        visit(group_range{first, last - first, triangles});
                    first = last;
                }
            };
            std::size_t group_count = 0;
            group_ranges([&](auto) { ++group_count; });
            workspace.reserve(group_count * range_bytes);
            std::pmr::vector<group_range> groups(&memory);
            groups.reserve(group_count);
            group_ranges([&](auto range) { groups.push_back(range); });
            std::ranges::sort(groups, {}, [&](const auto& group) { return ordered[group.first].ordinal; });
            admission.reserve(groups.size() * charge::part + total * triangle_bytes);
            result.parts.reserve(groups.size());
            result.mesh.vertices.reserve(static_cast<std::size_t>(3U * total));
            result.mesh.indices.reserve(static_cast<std::size_t>(3U * total));
            result.mesh.triangles.reserve(static_cast<std::size_t>(total));
            workspace.reserve(outlines.edges.size() * 32U);
            const auto outline_hashes = terrain_outline_stamps(outlines, memory);
            optional_indices optional(outlines, scene, workspace, memory);
            terrain_feather_work feather_budget;
            for (const auto& group : groups) {
                const auto order = std::span(ordered).subspan(group.first, group.size);
                const terrain_mesh_view inputs(input.canonical.rows, input.coverage, order);
                const auto key = key_of(order.front());
                auto scratch = admission.subscope();
                const auto before_part = feather_budget;
                const auto build = [&] {
                    scratch.reserve(terrain_mesh_workspace(group.triangles));
                    optional.prepare(scope, inputs, memory);
                    return build_terrain_mesh(scope, inputs, key.anchor, outlines, optional.rows(), group.triangles,
                                              memory, &scratch, &feather_budget);
                };
                const auto mesh = [&] {
                    try {
                        return build();
                    } catch (const refusal_error& error) {
                        if (error.detail.reason != reason::work_capacity_exceeded ||
                            error.detail.budget().view() != "MaxPreparedBytes" || optional.bytes() == 0)
                            throw;
                        scratch.keep(0);
                        optional.discard();
                        feather_budget = before_part;
                        return build();
                    }
                }();
                if (mesh.triangles.empty())
                    continue;
                const auto bounds = part_bounds(mesh.vertices, key.anchor);
                result.parts.push_back({key.sheet, key.anchor, bounds, result.mesh.vertices.size(),
                                        mesh.vertices.size(), result.mesh.triangles.size(), mesh.triangles.size(),
                                        terrain_part_content_stamp(mesh, key.anchor),
                                        terrain_part_dependency_stamp(input, inputs, order, outlines, outline_hashes)});
                result.mesh.vertices.insert(result.mesh.vertices.end(), mesh.vertices.begin(), mesh.vertices.end());
                result.mesh.indices.insert(result.mesh.indices.end(), mesh.indices.begin(), mesh.indices.end());
                result.mesh.triangles.insert(result.mesh.triangles.end(), mesh.triangles.begin(), mesh.triangles.end());
            }
        }
        result.retained_bytes = terrain_published_bytes(admission);
        result.ownership = publish_terrain(admission);
        const auto counts = scene.counts();
        result.peak_bytes = counts.peak_bytes;
        result.prepared_faces = counts.prepared_faces;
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

terrain_window_input_result prepare_terrain_window(const map_effective_view& view,
                                                   std::span<const paint_region_set> paint,
                                                   const scene_acquisition_limits& limits,
                                                   std::pmr::memory_resource& memory) noexcept {
    try {
        auto owned = std::make_shared<scene_acquisition_admission>(limits);
        auto result = prepare_terrain_window(view, paint, *owned, memory);
        if (auto* input = std::get_if<terrain_window_input>(&result))
            input->owned_admission = std::move(owned);
        return result;
    } catch (const std::invalid_argument&) {
        return refusal(reason::value_outside_range).field_path("SceneAdmission");
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    }
}

terrain_window_result mesh_terrain_window(const terrain_window_input& input,
                                          std::pmr::memory_resource& memory) noexcept {
    if (input.admission == nullptr)
        return refusal(reason::reference_missing).field_path("SceneAdmission");
    return mesh_terrain_window(input, *input.admission, memory);
}

} // namespace khaoz::worlddata::map
