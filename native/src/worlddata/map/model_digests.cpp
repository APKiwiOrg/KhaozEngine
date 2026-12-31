#include "model_digests.hpp"

#include "folder_digests.hpp"
#include "folder_hash.hpp"
#include "folder_shapes.hpp"
#include "prefab_child_codec.hpp"
#include "refusal_error.hpp"
#include "scene_shape_reach.hpp"

#include <algorithm>
#include <set>
#include <variant>

namespace khaoz::worlddata::map {
namespace {

void write_point(form_writer& out, const std::array<float, 3>& point) {
    out.object({{"x", [&] { out.number(point[0]); }}, {"y", [&] { out.number(point[1]); }}, {"z", [&] {
                                                                                                 out.number(point[2]);
                                                                                             }}});
}

void write_bounds(form_writer& out, const std::optional<asset_bounds>& bounds) {
    if (!bounds)
        return out.null();
    out.object(
        {{"min", [&] { write_point(out, bounds->minimum); }}, {"max", [&] { write_point(out, bounds->maximum); }}});
}

template <typename Body> std::string model_digest(const fp::FpScope& scope, std::string_view name, const Body& body) {
    return short_hex(hash_named_list(scope, name, body));
}

/// The text of all that a digest says of a model beside its files.
constexpr std::uint64_t model_text = 1024;
/// An escape is six bytes long, and a hash with its marks takes less than this.
std::uint64_t text_with_hash(std::string_view name) noexcept { return 6 * std::uint64_t{name.size()} + 80; }

/// The room for the digest of a model with these files, and for the two lists of them.
std::uint64_t files_room(std::initializer_list<std::span<const std::string>> lists) noexcept {
    std::uint64_t text = model_text, rows = 0;
    for (const auto files : lists)
        for (const auto& id : files) {
            text += text_with_hash(id);
            rows += sizeof(model_file);
        }
    return hash_room(text) + rows;
}

void write_files(form_writer& out, std::span<const model_file> files) {
    out.array([&] {
        for (const auto& file : files)
            out.array([&] {
                out.text(file.id);
                out.text(file.sha256);
            });
    });
}

} // namespace

std::string model_boxes_digest(const fp::FpScope& scope, const asset_descriptor& asset, double radius,
                               model_attachments attached) {
    return model_digest(scope, "kemap/model-boxes/1", [&](form_writer& out) {
        out.number(asset.source_units_to_metres);
        write_bounds(out, asset.render_bounds);
        write_bounds(out, asset.lod_bounds);
        write_bounds(out, asset.light_bounds);
        out.number(radius);
        write_files(out, attached.supports);
        write_files(out, attached.lights);
    });
}

std::string model_solid_digest(const fp::FpScope& scope, const asset_descriptor& asset,
                               std::optional<std::string_view> collider, std::span<const model_file> supports) {
    return model_digest(scope, "kemap/model-solid/1", [&](form_writer& out) {
        out.number(asset.source_units_to_metres);
        if (collider)
            out.text(*collider);
        else
            out.null();
        write_files(out, supports);
    });
}

const asset_descriptor& model_digests::asset(std::string_view id) const {
    const auto* found = assets_.graph().find_asset(id);
    if (found == nullptr)
        reject(refusal(refusal_reason::reference_missing).asset_id(id));
    return *found;
}

const prefab_asset& model_digests::prefab(std::string_view id) const {
    const auto* found = assets_.find_prefab(id);
    if (found == nullptr)
        reject(refusal(refusal_reason::reference_missing).resource_id(id));
    return *found;
}

std::string_view model_digests::resource_sha256(std::string_view id) const {
    const auto* found = assets_.graph().find_resource(id);
    if (found == nullptr)
        reject(refusal(refusal_reason::reference_missing).resource_id(id));
    return found->declaration().reference.sha256;
}

double model_digests::radius(const asset_descriptor& asset) const {
    double radius = 0;
    for (const auto* id : {&asset.collision_resource_id, &asset.selection_resource_id}) {
        if (!*id)
            continue;
        const auto* resource = assets_.graph().find_resource(**id);
        if (resource == nullptr)
            reject(refusal(refusal_reason::reference_missing).resource_id(std::string_view(**id)));
        const auto reach = read_scene_shape_reach(resource->payload());
        if (const auto* error = std::get_if<refusal>(&reach))
            reject(*error);
        radius = std::max(radius, std::get<double>(reach));
    }
    return radius;
}

std::vector<model_file> model_digests::files_of(const std::vector<std::string>& ids) const {
    std::vector<model_file> files;
    files.reserve(ids.size());
    for (const auto& id : ids)
        files.push_back({id, resource_sha256(id)});
    return files;
}

const std::string& model_digests::asset_boxes(std::string_view id) {
    if (const auto known = boxes_.find(id); known != boxes_.end())
        return known->second;
    const auto& model = asset(id);
    const budget_room room(budget_, files_room({model.support_resource_ids, model.light_resource_ids}));
    const auto supports = files_of(model.support_resource_ids), lights = files_of(model.light_resource_ids);
    return keep(boxes_, id, model_boxes_digest(scope_, model, radius(model), {supports, lights}));
}

const std::string& model_digests::asset_solid(std::string_view id) {
    if (const auto known = solids_.find(id); known != solids_.end())
        return known->second;
    const auto& model = asset(id);
    const budget_room room(budget_, files_room({model.support_resource_ids}));
    std::optional<std::string_view> collider;
    if (model.collision_resource_id)
        collider = resource_sha256(*model.collision_resource_id);
    return keep(solids_, id, model_solid_digest(scope_, model, collider, files_of(model.support_resource_ids)));
}

const std::string& model_digests::keep(digests& all, std::string_view id, std::string digest) {
    // A node with the name and the digest.
    kept_.charge(256 + id.size());
    return all.emplace(id, std::move(digest)).first->second;
}

std::uint64_t model_digests::prefab_room(const prefab_asset& prefab) const {
    // A name stands in the node of a set and in a list. A child is written out before it goes into the hash.
    std::uint64_t text = model_text, rows = 0;
    for (const auto& child : prefab.children)
        if (const auto* placement = std::get_if<prefab_placement>(&child.value); placement && placement->asset_id) {
            text += text_with_hash(*placement->asset_id);
            rows += 128;
        }
    return hash_room(text) + rows;
}

std::vector<std::string_view> model_digests::assets_in(const prefab_asset& prefab) const {
    std::set<std::string_view, ordinal_less> assets;
    for (const auto& child : prefab.children)
        if (const auto* placement = std::get_if<prefab_placement>(&child.value);
            placement != nullptr && placement->asset_id && !placement->asset_id->empty())
            assets.insert(*placement->asset_id);
    return {assets.begin(), assets.end()};
}

std::string model_digests::prefab_boxes(std::string_view id) {
    const budget_room room(budget_, prefab_room(prefab(id)));
    return model_digest(scope_, "kemap/model-boxes/1", [&](form_writer& out) {
        out.text(resource_sha256(id));
        out.array([&] {
            for (const auto name : assets_in(prefab(id)))
                out.array([&] {
                    out.text(name);
                    out.text(asset_boxes(name));
                });
        });
    });
}

std::string model_digests::prefab_solid(std::string_view id) {
    const auto& definition = prefab(id);
    const auto* file = assets_.graph().find_resource(id);
    const auto text = file == nullptr ? std::uint64_t{0} : std::uint64_t{file->byte_count()};
    const budget_room room(budget_, prefab_room(definition) + hash_room(text) + 3 * text);
    return model_digest(scope_, "kemap/model-solid/1", [&](form_writer& out) {
        out.array([&] {
            for (const auto& child : definition.children) {
                std::string text;
                form_writer written(scope_, text, member_order::written);
                prefab_wire::converter<prefab_child>::write(written, child);
                write_child_shape(out, text);
            }
        });
        out.array([&] {
            for (const auto& captured : definition.materialized_attachments) {
                if (captured.kind != "Support")
                    continue;
                out.array([&] {
                    out.text(captured.placement.id);
                    out.text(captured.resource_id);
                    out.text(captured.resource_sha256);
                    prefab_wire::write_effective_transform(out, captured.placement_frame);
                    out.array([&] {
                        for (const auto& child : captured.children)
                            out.array([&] {
                                out.text(child.child.kind);
                                out.text(child.child.id);
                                prefab_wire::write_effective_transform(out, child.owner_local_pose);
                            });
                    });
                });
            }
        });
        out.array([&] {
            for (const auto name : assets_in(definition))
                out.array([&] {
                    out.text(name);
                    out.text(asset_solid(name));
                });
        });
    });
}

} // namespace khaoz::worlddata::map
