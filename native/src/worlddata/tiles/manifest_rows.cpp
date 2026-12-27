#include "manifest_rows.hpp"

#include "row_codec.hpp"

namespace khaoz::worlddata::tiles {
namespace {

using namespace row_codec;

void write_layer(writer& out, const manifest_foliage& l) {
    out.string(27, l.id);
    out.number(28, l.plane);
    out.number(29, l.origin_x);
    out.number(30, l.origin_z);
    out.number(31, l.cell_size);
    out.number(32, l.width);
    out.number(33, l.height);
    out.density(required_row(l.density));
    out.number(35, l.seed);
    out.number(36, l.spacing);
    out.number(37, l.scale_min);
    out.number(38, l.scale_max);
    out.number(39, l.root_offset);
    out.number(40, narrow(required_row(l.archetypes).size()));
    for (const auto& item : required_row(l.archetypes)) {
        const auto& model = required_row(item);
        out.string(41, model.id);
        out.number(42, model.weight);
    }
    out.number(43, narrow(l.allowed_underlays.size()));
    for (auto id : l.allowed_underlays)
        out.number(44, id);
    out.number(45, l.exclude_indoors);
    out.number(46, l.exclude_solid_objects);
    out.number(47, l.door_clearance);
    out.number(48, l.edge_fade);
}

manifest_foliage read_layer(reader& in) {
    manifest_foliage l;
    l.id = required_row(in.string(27));
    l.plane = in.number<i32>(28);
    l.origin_x = in.number<float>(29);
    l.origin_z = in.number<float>(30);
    l.cell_size = in.number<float>(31);
    l.width = in.number<i32>(32);
    l.height = in.number<i32>(33);
    l.density = in.density();
    l.seed = in.number<i32>(35);
    l.spacing = in.number<float>(36);
    l.scale_min = in.number<float>(37);
    l.scale_max = in.number<float>(38);
    l.root_offset = in.number<float>(39);
    auto& models = l.archetypes.emplace();
    for (auto n = in.count(40); n != 0; --n)
        models.emplace_back(foliage_archetype{required_row(in.string(41)), in.number<float>(42)});
    for (auto n = in.count(43); n != 0; --n)
        l.allowed_underlays.push_back(in.number<u16>(44));
    l.exclude_indoors = in.number<bool>(45);
    l.exclude_solid_objects = in.number<bool>(46);
    l.door_clearance = in.number<float>(47);
    l.edge_fade = in.number<float>(48);
    return l;
}

} // namespace

bool same_manifest_identity(const manifest& a, const manifest& b) {
    return a.id == b.id && a.display_name == b.display_name && a.next_object_id == b.next_object_id &&
           a.catalog_paths == b.catalog_paths && a.schema == b.schema && a.format_version == b.format_version &&
           a.source_name == b.source_name;
}

std::string encode_manifest_rows(const manifest& m) {
    writer out;
    out.number(1, static_cast<u32>(m.format_version));
    out.string(2, m.id);
    out.string(3, m.display_name);
    out.number(4, m.tile_size);
    out.number(5, m.plane_count);
    out.number(6, m.plane_height);
    out.number(7, m.next_object_id);
    out.number(8, narrow(required_row(m.catalog_paths).size()));
    out.number(9, narrow(required_row(m.regions).size()));
    out.number(10, narrow(required_row(m.markers).size()));
    for (const auto& path : required_row(m.catalog_paths))
        out.string(11, path);
    for (const auto& item : required_row(m.regions)) {
        const auto& region = required_row(item);
        out.number(12, true);
        out.number(13, region.rx);
        out.number(14, region.rz);
        out.string(15, region.hash);
    }
    for (const auto& item : required_row(m.markers)) {
        const auto& marker = required_row(item);
        out.number(16, true);
        out.string(17, marker.name);
        out.number(18, marker.x);
        out.number(19, marker.z);
        out.number(20, marker.plane);
        out.tags(21, marker.tags);
    }
    out.string(23, m.schema);
    out.string(24, m.source_name);
    out.action(25, m.foliage_action, m.foliage_layers.has_value());
    if (m.foliage_layers) {
        out.number(26, narrow(m.foliage_layers->size()));
        for (const auto& layer : *m.foliage_layers)
            write_layer(out, required_row(layer));
    }
    out.action(49, m.clearance_action, m.clearance.has_value());
    if (m.clearance) {
        const auto& c = *m.clearance;
        out.string(50, c.mesh_root);
        out.number(51, c.cell_size);
        out.string(52, c.waiver_tag);
        out.number(53, narrow(required_row(c.rules).size()));
        for (const auto& item : required_row(c.rules)) {
            const auto& rule = required_row(item);
            out.string(54, rule.name);
            out.number(55, rule.tolerance);
            out.tags(56, rule.subject_tags);
            out.tags(58, rule.obstacle_tags);
        }
    }
    return out.finish();
}

bool decode_manifest_rows(std::string_view bytes, manifest& value) {
    try {
        reader in(bytes);
        manifest m;
        m.format_version = static_cast<i32>(in.number<u32>(1));
        m.id = in.string(2);
        m.display_name = in.string(3);
        m.tile_size = in.number<float>(4);
        m.plane_count = in.number<i32>(5);
        m.plane_height = in.number<float>(6);
        m.next_object_id = in.number<i64>(7);
        const auto paths = in.count(8);
        const auto regions = in.count(9);
        const auto markers = in.count(10);
        auto& path_rows = m.catalog_paths.emplace();
        auto& region_rows = m.regions.emplace();
        auto& marker_items = m.markers.emplace();
        for (u32 i = 0; i < paths; ++i)
            path_rows.push_back(in.string(11));
        for (u32 i = 0; i < regions; ++i) {
            if (!in.number<bool>(12))
                return false;
            region_rows.emplace_back(manifest_region{in.number<i32>(13), in.number<i32>(14), in.string(15)});
        }
        for (u32 i = 0; i < markers; ++i) {
            if (!in.number<bool>(16))
                return false;
            marker_items.emplace_back(manifest_marker{required_row(in.string(17)), in.number<i32>(18),
                                                      in.number<i32>(19), in.number<i32>(20), in.tags(21)});
        }
        m.schema = in.string(23);
        m.source_name = required_row(in.string(24));
        m.foliage_action = in.action(25);
        if (m.foliage_action == block_action::replace) {
            auto& layers = m.foliage_layers.emplace();
            for (auto n = in.count(26); n != 0; --n)
                layers.emplace_back(read_layer(in));
        }
        m.clearance_action = in.action(49);
        if (m.clearance_action == block_action::replace) {
            auto& c = m.clearance.emplace();
            c.mesh_root = required_row(in.string(50));
            c.cell_size = in.number<float>(51);
            c.waiver_tag = in.string(52);
            auto& rules = c.rules.emplace();
            for (auto n = in.count(53); n != 0; --n) {
                auto& r = rules.emplace_back().emplace();
                r.name = required_row(in.string(54));
                r.tolerance = in.number<float>(55);
                r.subject_tags = in.tags(56);
                r.obstacle_tags = in.tags(58);
                if (!r.subject_tags || !r.obstacle_tags)
                    return false;
            }
        }
        refusal_detail error;
        if (!in.done() || !index_manifest(m, {manifest_input_tag::trusted_live, {}, {}}, error) ||
            marker_items.size() != markers)
            return false;
        value = std::move(m);
        return true;
    } catch (const invalid_manifest_row&) {
        return false;
    }
}

} // namespace khaoz::worlddata::tiles
