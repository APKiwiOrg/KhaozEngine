#include "plant_dependencies.hpp"

#include "asset_graph.hpp"
#include "plant_raster.hpp"
#include "refusal_error.hpp"
#include "root_surfaces.hpp"
#include "scene_foliage_kernel.hpp"
#include "support_selection.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <set>

namespace khaoz::worlddata::map {
namespace {

using dependency_parts = plant_dependency_parts;

std::int32_t bits(float value) noexcept { return std::bit_cast<std::int32_t>(value); }
std::int64_t bits(double value) noexcept { return std::bit_cast<std::int64_t>(value); }

std::string policy_part(const foliage::layer& layer) {
    return dependency_parts::join("policy", layer.sampling.id, layer.sampling.version,
                                  bits(layer.sampling.normal_boundary_height));
}

/// In format 10 a batch depends only on the samples that it can read, so a raster can grow elsewhere.
std::string raster_part(const fp::FpScope& scope, const foliage::layer& layer, foliage::coord chunk) {
    const auto place =
        dependency_parts::join("raster", bits(layer.origin_x), bits(layer.origin_z), bits(layer.cell_size));
    if (layer.number == 0)
        return dependency_parts::join(place, layer.width, layer.depth);
    const auto read = plant_density_samples(scope, layer, chunk);
    if (!read)
        return dependency_parts::join(place, "off");
    return dependency_parts::join(place, read->minimum.x, read->minimum.z, read->maximum.x, read->maximum.z);
}

/// The members with which every batch digest of a chunk starts.
void write_batch_head(form_writer& out, const foliage::layer& layer, foliage::coord chunk) {
    out.text(layer.number == 0 ? "kemap/foliage-batch/2" : "kemap/foliage-batch/3");
    out.text(layer.id);
    out.integer(chunk.x);
    out.integer(chunk.z);
    out.integer(1);
}

std::string binding_part(const foliage::binding& binding) {
    return binding.kind == foliage::support_kind::surface
               ? dependency_parts::join("binding", "Surface", binding.id, "", "null", "null", "null")
               : dependency_parts::join("binding", "Space", "", binding.id, bits(binding.reference_y),
                                        bits(binding.search_below), bits(binding.search_above));
}

template <typename Write> std::string digest(const fp::FpScope& scope, Write write) {
    sha256_stream hash;
    std::string scratch;
    form_writer out(scope, scratch, member_order::written, hash);
    write(out);
    out.flush();
    return hex_text(hash.digest());
}

std::string surface_part(const effective_surface& surface) {
    constexpr std::array<std::string_view, 3> roles{"SupportFloor", "Ceiling", "PaintOverride"};
    constexpr std::array<std::string_view, 2> policies{"Native", "LegacyTileWorld"};
    const auto& ground = surface.ground;
    const auto& frame = ground.frame.lattice;
    const auto ratio = [](const auto& units) {
        return std::to_string(units.numerator) + "/" + std::to_string(units.denominator);
    };
    return dependency_parts::join("surface", ground.id, roles[ground.role], policies[ground.policy],
                                  surface.paint_target.value_or(""), ground.paint_priority,
                                  ratio(frame.cell_unit_metres), ratio(frame.height_unit_metres),
                                  frame.rows == row_direction::negative_z ? "NegativeZ" : "PositiveZ", "WorldY0");
}

class dependency_resources {
  public:
    dependency_resources(form_writer& out, const asset_graph& assets) : out_(out), assets_(assets) {}

    void write(std::string_view id) {
        out_.text(id);
        pending_.push_back(id);
        while (!pending_.empty()) {
            const auto current = pending_.back();
            pending_.pop_back();
            if (!written_.insert(current).second)
                continue;
            const auto* found = assets_.find_resource(current);
            if (found == nullptr)
                reject(refusal(refusal_reason::reference_missing).resource_id(current));
            const auto& resource = found->declaration();
            out_.array([&] {
                out_.text(current);
                out_.text(resource.reference.sha256);
                out_.integer(static_cast<std::uint8_t>(resource.kind));
                out_.array([&] {
                    for (const auto& dependency : resource.dependencies)
                        out_.text(dependency);
                });
            });
            pending_.insert(pending_.end(), resource.dependencies.rbegin(), resource.dependencies.rend());
        }
    }

  private:
    form_writer& out_;
    const asset_graph& assets_;
    std::set<std::string_view, ordinal_less> written_;
    std::vector<std::string_view> pending_;
};

} // namespace

void plant_dependency_parts::write(form_writer& out) {
    std::ranges::sort(parts_, ordinal_less{});
    const auto duplicates = std::ranges::unique(parts_);
    for (const auto& part : std::ranges::subrange(parts_.begin(), duplicates.begin()))
        out.text(part);
}

std::string plant_binding_digest(const fp::FpScope& scope, const foliage::binding& binding) {
    const bool named = binding.kind == foliage::support_kind::surface;
    return digest(scope, [&](form_writer& out) {
        out.object({
            {"Kind", [&] { out.integer(static_cast<std::uint8_t>(binding.kind)); }},
            {"SurfaceId", [&] { named ? out.text(binding.id) : out.null(); }},
            {"SpaceId", [&] { named ? out.null() : out.text(binding.id); }},
            {"ReferenceY", [&] { named ? out.null() : out.number(binding.reference_y); }},
            {"SearchBelow", [&] { named ? out.null() : out.number(binding.search_below); }},
            {"SearchAbove", [&] { named ? out.null() : out.number(binding.search_above); }},
        });
    });
}

std::string plant_patch_part(patch_key_view key) {
    return dependency_parts::join(key.surface_id, key.slot_x, key.slot_z);
}

std::string plant_patch_identity(patch_key_view key) {
    return "MapPatchKey { SurfaceId = " + std::string(key.surface_id) + ", SlotX = " + std::to_string(key.slot_x) +
           ", SlotZ = " + std::to_string(key.slot_z) + " }";
}

std::string plant_face_identity(const support_result& seat) {
    if (!seat.face)
        return {};
    const auto& face = *seat.face;
    return "MapFaceKey { OwnerId = " + std::string(face.owner) + ", Patch = " + plant_patch_identity(face.patch) +
           ", Primitive = " + std::to_string(face.cell) + ", ParentTriangle = " + std::to_string(face.parent) +
           ", Child = " + std::to_string(face.child) +
           ", Side = " + (face.side == boundary_side::front ? "Front" : "Back") + " }";
}

std::string plant_footprint_part(foliage::rect value) {
    return dependency_parts::join(std::to_string(bits(value.min_x)), bits(value.min_z), bits(value.max_x),
                                  bits(value.max_z));
}

void describe_plant_pose(plant_dependency_parts& into, std::string_view section, std::string_view kind,
                         std::string_view id, const space_pose& pose) {
    if (section == "transform") {
        auto key = std::string(kind);
        key.push_back(':');
        key.append(id);
        into.add(section, key, bits(pose.x), bits(pose.y), bits(pose.z), bits(pose.yaw_radians), bits(pose.scale));
    } else {
        into.add(section, kind, id, bits(pose.x), bits(pose.y), bits(pose.z), bits(pose.yaw_radians), bits(pose.scale));
    }
}

void describe_plant_support(plant_dependency_parts& into, const fp::FpScope& scope, const plant_chunk_view& chunk,
                            std::span<const foliage::chunk* const> density,
                            std::span<const foliage_paint_target> paint) {
    const auto& layer = *chunk.layer;
    into.add(policy_part(layer));
    into.add(raster_part(scope, layer, chunk.chunk));
    into.add(binding_part(layer.support));
    if (const auto keys = plant_density_dependencies(scope, layer, chunk.chunk))
        for (auto z = keys->minimum.z; z <= keys->maximum.z; ++z)
            for (auto x = keys->minimum.x; x <= keys->maximum.x; ++x) {
                const foliage::coord key{x, z};
                const auto named = std::ranges::lower_bound(density, key, foliage::before, &foliage::chunk::key);
                into.add("density", x, z,
                         named == density.end() || (*named)->key != key ? "absent" : hex_text((*named)->sha256));
            }
    std::string allowed;
    for (const auto material : layer.allowed_materials) {
        if (!allowed.empty())
            allowed.push_back(',');
        allowed.append(std::to_string(material));
    }
    into.add("allowed", allowed, "indoors", layer.exclude_indoors ? "True" : "False");
    for (const auto& material : layer.materials)
        into.add("material", material.id, material.resource_id,
                 foliage::material_names[static_cast<std::size_t>(material.kind)]);
    const auto& view = *chunk.effective;
    for (const auto& read : view.reads)
        if (read.status == surface_patch_status::present)
            into.add("patch", plant_patch_part(read.key), read.digest);
    for (const auto& read : view.known_empty)
        into.add("empty", read.surface_id, read.slots.min_x, read.slots.min_z, read.slots.max_x, read.slots.max_z);
    for (const auto& read : view.records) {
        into.add("record", read.reference.id, plant_patch_part(read.reference.anchor));
        if (read.pose)
            describe_plant_pose(into, "transform", "Record", read.reference.id, *read.pose);
    }
    for (const auto& target : paint)
        into.add("paint", target.id, target.digest);
    for (const auto& surface : view.surfaces) {
        into.add(surface_part(surface));
        if (surface.pose)
            describe_plant_pose(into, "transform", "Surface", surface.ground.id, *surface.pose);
    }
}

std::string plant_off_raster_digest(const fp::FpScope& scope, const foliage::layer& layer, foliage::coord chunk) {
    return digest(scope, [&](form_writer& out) {
        out.array([&] {
            write_batch_head(out, layer, chunk);
            out.text("off-raster");
            out.text(policy_part(layer));
            out.text(raster_part(scope, layer, chunk));
        });
    });
}

std::string plant_dependency_digest(const fp::FpScope& scope, const plant_chunk_view& chunk, const asset_graph& assets,
                                    plant_dependency_parts& dependencies) {
    const auto& layer = *chunk.layer;
    return digest(scope, [&](form_writer& out) {
        out.array([&] {
            write_batch_head(out, layer, chunk.chunk);
            dependencies.write(out);
            out.integer(layer.seed);
            for (float value : {layer.spacing, layer.scale_min, layer.scale_max, layer.root_offset})
                out.integer(bits(value));
            dependency_resources resources(out, assets);
            for (const auto& model : layer.models) {
                out.text(model.asset_id);
                out.integer(bits(model.weight));
                const auto* asset = assets.find_asset(model.asset_id);
                if (asset == nullptr)
                    reject(refusal(refusal_reason::reference_missing).asset_id(model.asset_id));
                out.integer(bits(asset->source_units_to_metres));
                resources.write(asset->mesh_resource_id);
                for (const auto& id : asset->material_resource_ids)
                    resources.write(id);
            }
            for (const auto& material : layer.materials)
                resources.write(material.resource_id);
        });
    });
}

} // namespace khaoz::worlddata::map
