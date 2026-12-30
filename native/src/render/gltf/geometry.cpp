#include "geometry.hpp"

#include "common/fp_scope.hpp"
#include "common/matrix_inverse.hpp"
#include "coverage_source.hpp"
#include "document.hpp"
#include "geometry_budget.hpp"
#include "geometry_streams.hpp"
#include "geometry_vertex.hpp"
#include "refusal.hpp"
#include "render/frame_math.hpp"
#include "tables.hpp"
#include "weld_mesh.hpp"
#include "work.hpp"
#include "world_matrices.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>
#include <span>
#include <stdexcept>
#include <utility>
#include <vector>

namespace khaoz::render::gltf {
namespace {

constexpr corner_transform unplaced{identity_matrix, identity_matrix, true};

struct primitive_use {
    primitive_stream stream;
    const primitive_row* primitive;
};

struct mesh_plan {
    std::vector<primitive_use> primitives;
    std::vector<std::uint32_t> nodes;
};

class geometry_plan {
  public:
    geometry_plan(const fp::FpScope& scope, const loaded_document& document, fp::runtime_math math, work_count& work,
                  std::span<const frame_vec4> base_colors)
        : streams_(document.content.accessors, work), meshes(document.tables.meshes.size()),
          transforms(document.tables.nodes.size()) {
        const auto& tables = document.tables;
        if (!base_colors.empty() && base_colors.size() != tables.materials.size())
            throw std::invalid_argument("Base colours must cover the material table");

        std::uint32_t ordinal = 0;
        for (std::size_t mesh = 0; mesh < meshes.size(); ++mesh) {
            for (const auto& primitive : tables.meshes[mesh].primitives) {
                const subject at{gltf_table::primitives, ordinal++};
                if (primitive_corner_bound(primitive, document.content.accessors) == 0)
                    continue;
                const auto color = base_color(tables, primitive.material, base_colors);
                meshes[mesh].primitives.push_back({bind_primitive(primitive, streams_, at, color), &primitive});
            }
        }

        const auto worlds = world_matrices(scope, document, math);
        for (std::uint32_t node = 0; node < tables.nodes.size(); ++node) {
            const auto mesh = tables.nodes[node].mesh;
            if (!mesh)
                continue;
            const auto& world = worlds[node].get();
            auto& plan = meshes[mesh->get()];
            if (plan.primitives.empty())
                continue;
            plan.nodes.push_back(node);
            transforms[node] = transform_for(scope, world, math);
            transforms[node].node = node;
        }
    }

    template <class Emit> void for_instances(const mesh_plan& mesh, const Emit& emit) const {
        if (mesh.nodes.empty())
            emit(unplaced, -1);
        else
            for (const auto node : mesh.nodes)
                emit(transforms[node], static_cast<std::int32_t>(node));
    }

  private:
    geometry_streams streams_;

  public:
    std::vector<mesh_plan> meshes;
    std::vector<corner_transform> transforms;
};

struct part_mesh {
    const mesh_plan* mesh;
    std::vector<const primitive_use*> operations;
};

struct part_plan {
    std::optional<material_index> material;
    std::vector<part_mesh> meshes;
};

std::vector<part_plan> index_parts(const geometry_plan& plan, const document_tables& tables) {
    constexpr auto unused = std::numeric_limits<std::size_t>::max();
    const auto material_key = [&](std::optional<material_index> material) -> std::size_t {
        return material ? material->get() : tables.materials.size();
    };
    std::vector<std::size_t> lookup(tables.materials.size() + 1, unused);
    std::vector<part_plan> parts;
    for (const auto& mesh : tables.meshes) {
        for (const auto& primitive : mesh.primitives) {
            auto& index = lookup[material_key(primitive.material)];
            if (index == unused) {
                index = parts.size();
                parts.push_back({primitive.material, {}});
            }
        }
    }
    for (const auto& mesh : plan.meshes) {
        for (const auto& primitive : mesh.primitives) {
            const auto index = lookup[material_key(primitive.primitive->material)];
            auto& uses = parts[index].meshes;
            if (uses.empty() || uses.back().mesh != &mesh)
                uses.push_back({&mesh, {}});
            uses.back().operations.push_back(&primitive);
        }
    }
    return parts;
}

template <class Observe>
void append(weld_mesh& output, const primitive_stream& stream, const corner_transform& transform, fp::runtime_math math,
            work_count& work, const Observe& observe) {
    work.visit_primitive(stream.triangles.triangle_count);
    for_triangles(stream.triangles, [&](const std::array<std::uint32_t, 3>& triangle) {
        const auto [a, b, c] = triangle;
        output.add({stream.corner(a, transform, math.fused_steps), stream.corner(b, transform, math.fused_steps),
                    stream.corner(c, transform, math.fused_steps)});
        observe(triangle);
    });
}

void append(weld_mesh& output, const primitive_stream& stream, const corner_transform& transform, fp::runtime_math math,
            work_count& work) {
    append(output, stream, transform, math, work, [](const auto&) {});
}

class rigid_source_writer {
  public:
    rigid_source_writer(const document_tables& tables, std::uint32_t corners)
        : tables_(tables), seen_(tables.nodes.size() + tables.meshes.size()) {
        record.rigid_corner_indices.reserve(corners);
    }

    void append_use(weld_mesh& output, const primitive_use& use, const corner_transform& transform,
                    fp::runtime_math math, work_count& work, std::uint32_t mesh, std::int32_t node,
                    std::uint32_t part) {
        const auto first = static_cast<std::uint32_t>(output.corner_count());
        append(output, use.stream, transform, math, work, [&](const auto& indices) {
            record.rigid_corner_indices.insert(record.rigid_corner_indices.end(), indices.begin(), indices.end());
        });
        const auto count = static_cast<std::uint32_t>(output.corner_count()) - first;
        if (count == 0)
            return;

        const auto slot = node < 0 ? tables_.nodes.size() + mesh : static_cast<std::uint32_t>(node);
        if (!seen_[slot]) {
            record.occurrences.push_back({mesh, node, transform.world});
            seen_[slot] = true;
        }
        const auto ordinal = static_cast<std::uint32_t>(use.primitive - tables_.meshes[mesh].primitives.data());
        record.uses.push_back({mesh, ordinal, node, part, first, count, first / 3, count / 3});
    }

    coverage_source record;

  private:
    const document_tables& tables_;
    std::vector<bool> seen_;
};

void append_mesh(weld_mesh& output, const mesh_plan& mesh, const corner_transform& transform, fp::runtime_math math,
                 work_count& work) {
    for (const auto& use : mesh.primitives)
        append(output, use.stream, transform, math, work);
}

} // namespace

rigid_mesh load_geometry(const loaded_document& document, fp::runtime_math math, work_count& work,
                         std::span<const frame_vec4> base_colors, std::optional<uint32_t> planned_corners) {
    if (!planned_corners)
        static_cast<void>(budget_geometry(document.tables, document.content, work));
    const fp::FpScope scope;
    const geometry_plan plan(scope, document, math, work, base_colors);
    weld_mesh output(work);
    for (const auto& mesh : plan.meshes)
        if (!mesh.primitives.empty())
            plan.for_instances(
                mesh, [&](const auto& transform, std::int32_t) { append_mesh(output, mesh, transform, math, work); });
    auto result = output.finish();
    if (result.indices.empty())
        refuse(refusal_reason::no_triangles, {});
    return result;
}

std::vector<rigid_mesh> load_groups(const loaded_document& document, fp::runtime_math math, work_count& work,
                                    std::span<const frame_vec4> base_colors, std::optional<uint32_t> planned_corners) {
    if (!planned_corners)
        static_cast<void>(budget_geometry(document.tables, document.content, work));
    const fp::FpScope scope;
    const geometry_plan plan(scope, document, math, work, base_colors);
    std::vector<rigid_mesh> groups;
    const auto add_group = [&](const mesh_plan& mesh, const corner_transform& transform) {
        if (mesh.primitives.empty())
            return;
        weld_mesh output(work);
        append_mesh(output, mesh, transform, math, work);
        auto group = output.finish();
        if (!group.indices.empty())
            groups.push_back(std::move(group));
    };
    for (std::size_t node = 0; node < document.tables.nodes.size(); ++node)
        if (const auto mesh = document.tables.nodes[node].mesh)
            add_group(plan.meshes[mesh->get()], plan.transforms[node]);
    for (const auto& mesh : plan.meshes)
        if (mesh.nodes.empty())
            add_group(mesh, unplaced);
    if (groups.empty())
        refuse(refusal_reason::no_triangles, {});
    return groups;
}

std::vector<material_part> load_material_parts(const loaded_document& document, fp::runtime_math math, work_count& work,
                                               std::span<const frame_vec4> base_colors, coverage_source* source,
                                               std::optional<uint32_t> planned_corners) {
    const auto corners = planned_corners ? *planned_corners : budget_geometry(document.tables, document.content, work);
    const fp::FpScope scope;
    const geometry_plan plan(scope, document, math, work, base_colors);
    const auto pieces = index_parts(plan, document.tables);
    std::optional<rigid_source_writer> writer;
    if (source)
        writer.emplace(document.tables, corners);

    std::vector<material_part> parts;
    for (const auto& piece : pieces) {
        weld_mesh output(work);
        for (const auto& mesh : piece.meshes) {
            plan.for_instances(*mesh.mesh, [&](const auto& transform, std::int32_t node) {
                if (writer) {
                    const auto ordinal = static_cast<std::uint32_t>(mesh.mesh - plan.meshes.data());
                    const auto part = static_cast<std::uint32_t>(parts.size());
                    for (const auto* use : mesh.operations)
                        writer->append_use(output, *use, transform, math, work, ordinal, node, part);
                } else {
                    for (const auto* use : mesh.operations)
                        append(output, use->stream, transform, math, work);
                }
            });
        }
        auto part = output.finish();
        if (!part.indices.empty()) {
            parts.push_back({piece.material, std::move(part)});
            if (writer)
                writer->record.materials.push_back(source_material(document.tables, piece.material));
        }
    }
    if (parts.empty())
        refuse(refusal_reason::no_triangles, {});
    if (source && writer)
        *source = std::move(writer->record);
    return parts;
}

} // namespace khaoz::render::gltf
