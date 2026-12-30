#include "foliage.hpp"

#include "root_digest.hpp"
#include "root_surfaces.hpp"

#include "../common/base64.hpp"

#include <algorithm>
#include <cstdint>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map::foliage {
namespace {

enum class output_form : std::uint8_t { authored, inline_storage, manifest_storage };

template <typename Enum, std::size_t Size>
std::string_view spelling(Enum kind, const std::array<std::string_view, Size>& names) {
    return names[static_cast<std::size_t>(kind)];
}

class writer {
  public:
    writer(form_writer& out, output_form form) : out_(out), form_(form) {}
    void write(const block& value);
    void write_layer(const layer& row, std::optional<std::span<const chunk* const>> candidates = {});

  private:
    void write_binding(const binding& value);
    void write_owner(const owner_ref& value);
    void write_rect(const rect& value);
    void write_chunk(const layer& row, const chunk& value);
    void write_pack(const pack& value);
    void write_coord(coord value);

    template <typename Row, typename Write> void array(const std::vector<Row>& rows, Write emit) {
        out_.array([&] {
            for (const auto& row : rows)
                emit(row);
        });
    }

    form_writer& out_;
    output_form form_;
};

void writer::write_binding(const binding& value) {
    if (value.kind == support_kind::surface) {
        out_.object({{"kind", [&] { out_.text("Surface"); }}, {"surfaceId", [&] { out_.text(value.id); }}});
        return;
    }
    out_.object({
        {"kind", [&] { out_.text("Space"); }},
        {"spaceId", [&] { out_.text(value.id); }},
        {"referenceY", [&] { out_.number(value.reference_y); }},
        {"searchBelow", [&] { out_.number(value.search_below); }},
        {"searchAbove", [&] { out_.number(value.search_above); }},
    });
}

void writer::write_owner(const owner_ref& value) {
    out_.object({
        {"scope", [&] { out_.text(spelling(value.scope, scope_names)); }},
        {"kind", [&] { out_.text(spelling(value.kind, child_names)); }},
        {"id", [&] { out_.text(value.id); }},
    });
}

void writer::write_rect(const rect& value) {
    out_.object({
        {"minX", [&] { out_.number(value.min_x); }},
        {"minZ", [&] { out_.number(value.min_z); }},
        {"maxX", [&] { out_.number(value.max_x); }},
        {"maxZ", [&] { out_.number(value.max_z); }},
    });
}

void writer::write_coord(coord value) {
    out_.object({{"x", [&] { out_.integer(value.x); }}, {"z", [&] { out_.integer(value.z); }}});
}

void writer::write_chunk(const layer& row, const chunk& value) {
    if (form_ == output_form::manifest_storage) {
        const auto& stored = row.stored_chunks[value.index];
        out_.object({
            {"layerId", [&] { out_.text(row.id); }},
            {"x", [&] { out_.integer(value.key.x); }},
            {"z", [&] { out_.integer(value.key.z); }},
            {"ownerRegion", [&] { write_coord(stored.owner_region); }},
            {"regions", [&] { array(stored.regions, [&](coord region) { write_coord(region); }); }},
            {"sha256", [&] { out_.text(hex_text(value.sha256)); }},
            {"packSha256", [&] { out_.text(stored.pack_sha256); }},
            {"dataOffset", [&] { out_.integer(stored.data_offset); }},
        });
        return;
    }
    std::vector<form_writer::member> members{
        {"x", [&] { out_.integer(value.key.x); }},
        {"z", [&] { out_.integer(value.key.z); }},
    };
    if (form_ == output_form::authored)
        members.push_back({"sha256", [&] { out_.text(hex_text(value.sha256)); }});
    else
        members.push_back({"density", [&] { out_.text(encode_base64(row.densities[value.index])); }});
    out_.object(std::move(members));
}

void writer::write_pack(const pack& value) {
    out_.object({
        {"layerId", [&] { out_.text(value.layer_id); }},
        {"region", [&] { write_coord(value.region); }},
        {"payloadSha256", [&] { out_.text(value.sha256); }},
        {"chunkCount", [&] { out_.integer(value.chunk_count); }},
        {"byteLength", [&] { out_.integer(value.byte_length); }},
    });
}

void writer::write_layer(const layer& row, std::optional<std::span<const chunk* const>> candidates) {
    out_.object({
        {"payloadVersion", [&] { out_.integer(1); }},
        {"id", [&] { out_.text(row.id); }},
        {"support", [&] { write_binding(row.support); }},
        {"originX", [&] { out_.number(row.origin_x); }},
        {"originZ", [&] { out_.number(row.origin_z); }},
        {"cellSize", [&] { out_.number(row.cell_size); }},
        {"width", [&] { out_.integer(row.width); }},
        {"depth", [&] { out_.integer(row.depth); }},
        {"rowDirection", [&] { out_.text(spelling(row.direction, direction_names)); }},
        {"seed", [&] { out_.integer(row.seed); }},
        {"spacing", [&] { out_.number(row.spacing); }},
        {"scaleMin", [&] { out_.number(row.scale_min); }},
        {"scaleMax", [&] { out_.number(row.scale_max); }},
        {"rootOffset", [&] { out_.number(row.root_offset); }},
        {"models",
         [&] {
             array(row.models, [&](const model& value) {
                 out_.object(
                     {{"assetId", [&] { out_.text(value.asset_id); }}, {"weight", [&] { out_.number(value.weight); }}});
             });
         }},
        {"allowedVisibleMaterials", [&] { array(row.allowed_materials, [&](auto value) { out_.integer(value); }); }},
        {"materials",
         [&] {
             array(row.materials, [&](const material& value) {
                 out_.object({
                     {"id", [&] { out_.integer(value.id); }},
                     {"resourceId", [&] { out_.text(value.resource_id); }},
                     {"kind", [&] { out_.text(spelling(value.kind, material_names)); }},
                 });
             });
         }},
        {"policy",
         [&] {
             out_.object({
                 {"id", [&] { out_.text(row.sampling.id); }},
                 {"version", [&] { out_.integer(row.sampling.version); }},
                 {"normalBoundaryHeight", [&] { out_.number(row.sampling.normal_boundary_height); }},
             });
         }},
        {"excludeIndoors", [&] { out_.boolean(row.exclude_indoors); }},
        {"excludeSolidObjects", [&] { out_.boolean(row.exclude_solid_objects); }},
        {"doorClearance", [&] { out_.number(row.door_clearance); }},
        {"edgeFade", [&] { out_.number(row.edge_fade); }},
        {"compatibilityOrdinals",
         [&] {
             array(row.ordinals, [&](const compatibility_ordinal& value) {
                 out_.object({
                     {"surfaceId", [&] { out_.text(value.surface_id); }},
                     {"ordinal", [&] { out_.integer(value.ordinal); }},
                 });
             });
         }},
        {"clearanceRules",
         [&] {
             array(row.rules, [&](const rule& value) {
                 std::vector<form_writer::member> members{
                     {"id", [&] { out_.text(value.id); }},
                     {"assetId", [&] { out_.text(value.asset_id); }},
                 };
                 if (value.placement_tag)
                     members.push_back({"placementTag", [&] { out_.text(*value.placement_tag); }});
                 members.push_back({"kind", [&] { out_.text(spelling(value.kind, clearance_names)); }});
                 members.push_back({"footprint", [&] { write_rect(value.footprint); }});
                 out_.object(std::move(members));
             });
         }},
        {"exceptionMasks",
         [&] {
             array(row.masks, [&](const mask& value) {
                 out_.object({
                     {"id", [&] { out_.text(value.id); }},
                     {"owner", [&] { write_owner(value.owner); }},
                     {"support", [&] { write_binding(value.support); }},
                     {"kind", [&] { out_.text(spelling(value.kind, clearance_names)); }},
                     {"footprint", [&] { write_rect(value.footprint); }},
                 });
             });
         }},
        {"ownerSupports",
         [&] {
             array(row.owners, [&](const owner_support& value) {
                 out_.object({
                     {"owner", [&] { write_owner(value.owner); }},
                     {"support", [&] { write_binding(value.support); }},
                 });
             });
         }},
        {"chunks",
         [&] {
             if (candidates) {
                 out_.array([&] {
                     for (const auto* entry : *candidates)
                         write_chunk(row, *entry);
                 });
             } else {
                 array(row.chunks, [&](const chunk& value) { write_chunk(row, value); });
             }
         }},
    });
}

void writer::write(const block& value) {
    std::vector<form_writer::member> members{
        {"payloadVersion", [&] { out_.integer(1); }},
        {"layers", [&] { array(value.layers, [&](const layer& row) { write_layer(row); }); }},
    };
    if (form_ == output_form::manifest_storage)
        members.push_back({"packs", [&] { array(value.packs, [&](const pack& row) { write_pack(row); }); }});
    out_.object(std::move(members));
}

} // namespace

void write_layer_projection(form_writer& out, const layer& raster, std::span<const chunk* const> candidates) {
    writer(out, output_form::authored).write_layer(raster, candidates);
}

void block::write(form_writer& out) const {
    // Only the native digest sorts its members, and C# copies the set for it before it writes anything.
    if (out.order() == member_order::ordinal)
        require_unique_chunks();
    writer(out, output_form::authored).write(*this);
}

// The copy refuses the first chunk key that a layer holds twice.
void block::require_unique_chunks() const {
    for (const auto& row : layers) {
        const auto twice = std::ranges::adjacent_find(row.chunks, std::ranges::equal_to{}, &chunk::key);
        if (twice != row.chunks.end())
            throw digest_refusal_error{refusal(refusal_reason::identity_duplicate)
                                           .layer_id(row.id)
                                           .foliage_chunk_x(twice->key.x)
                                           .foliage_chunk_z(twice->key.z)
                                           .subject_kind("advertised foliage chunk")};
    }
}

void block::write_storage(form_writer& out) const {
    writer(out, stored ? output_form::manifest_storage : output_form::inline_storage).write(*this);
}

} // namespace khaoz::worlddata::map::foliage
