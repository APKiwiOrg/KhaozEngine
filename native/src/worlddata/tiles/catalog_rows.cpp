#include "catalog_rows.hpp"

#include "row_codec.hpp"

namespace khaoz::worlddata::tiles {
namespace {

using namespace row_codec;

void optional_float(writer& out, u32 id, std::optional<float> value) {
    out.number(id, value.has_value());
    if (value)
        out.number(id + 1, *value);
}

std::optional<float> optional_float(reader& in, u32 id) {
    if (in.number<bool>(id))
        return in.number<float>(id + 1);
    return std::nullopt;
}

template <class List, class Write> void write_list(writer& out, u32 id, const std::optional<List>& items, Write write) {
    out.number(id, items.has_value());
    if (!items)
        return;
    out.number(id + 1, narrow(items->size()));
    for (const auto& item : *items) {
        out.number(id + 2, item.has_value());
        if (item)
            write(*item);
    }
}

template <class List, class Read> void read_list(reader& in, u32 id, std::optional<List>& items, Read read) {
    if (!in.number<bool>(id))
        return;
    auto& list = items.emplace();
    for (auto n = in.count(id + 1); n != 0; --n) {
        auto& item = list.emplace_back();
        if (in.number<bool>(id + 2))
            item = read();
    }
}

} // namespace

std::string encode_catalog_rows(const catalog_data& value, size_t* archetype_offset) {
    writer out;
    out.number(1, narrow(value.materials.size()));
    for (const auto& m : value.materials) {
        out.number(2, m.key);
        out.string(3, m.source_name);
        out.number(4, m.is_file);
        out.number(5, m.id);
        out.string(6, m.name);
        out.string(7, m.color);
        out.string(8, m.texture);
        out.string(9, m.normal_texture);
        out.string(10, m.roughness_texture);
        out.string(11, m.height_texture);
        optional_float(out, 12, m.height_blend_sharpness);
        out.number(14, m.feather.has_value());
        if (m.feather) {
            optional_float(out, 15, m.feather->width_metres);
            optional_float(out, 17, m.feather->breakup);
        }
        out.number(19, static_cast<i32>(m.tiling));
        out.number(20, static_cast<i32>(m.kind));
        optional_float(out, 21, m.tiles_per_metre);
        out.number(23, m.steep.has_value());
        if (m.steep) {
            out.number(24, m.steep->material);
            optional_float(out, 25, m.steep->from_degrees);
            optional_float(out, 27, m.steep->to_degrees);
        }
    }
    if (archetype_offset)
        *archetype_offset = out.size();
    out.number(29, narrow(value.archetypes.size()));
    for (const auto& a : value.archetypes) {
        out.string(30, a.key);
        out.string(31, a.source_name);
        out.number(32, a.is_file);
        out.string(33, a.id);
        out.string(34, a.name);
        out.string(35, a.mesh_ref);
        out.string(36, a.lod_mesh_ref);
        out.number(37, a.size_x);
        out.number(38, a.size_z);
        out.number(39, static_cast<i32>(a.collision));
        out.number(40, a.is_roof);
        out.number(41, a.interactive);
        out.number(42, a.yaw_offset_degrees);
        out.tags(43, a.tags);
        write_list(out, 45, a.walk_surfaces, [&](const catalog_surface& s) {
            out.number(48, s.height);
            optional_float(out, 49, s.min_x);
            optional_float(out, 51, s.max_x);
            optional_float(out, 53, s.min_z);
            optional_float(out, 55, s.max_z);
        });
        optional_float(out, 57, a.collision_height);
        write_list(out, 59, a.collision_boxes, [&](const catalog_box& b) {
            out.number(62, b.min_x);
            out.number(63, b.max_x);
            out.number(64, b.min_y);
            out.number(65, b.max_y);
            out.number(66, b.min_z);
            out.number(67, b.max_z);
            out.number(68, b.yaw_degrees);
        });
    }
    return out.finish();
}

bool decode_catalog_rows(std::string_view bytes, catalog_block& value) {
    try {
        reader in(bytes);
        catalog_data data;
        for (auto n = in.count(1); n != 0; --n) {
            auto& m = data.materials.emplace_back();
            m.key = in.number<u16>(2);
            if (!data.material_index.emplace(m.key, data.materials.size() - 1).second)
                return false;
            m.source_name = required_row(in.string(3));
            m.is_file = in.number<bool>(4);
            m.id = in.number<u16>(5);
            m.name = in.string(6);
            m.color = in.string(7);
            m.texture = in.string(8);
            m.normal_texture = in.string(9);
            m.roughness_texture = in.string(10);
            m.height_texture = in.string(11);
            m.height_blend_sharpness = optional_float(in, 12);
            if (in.number<bool>(14))
                m.feather = catalog_feather{optional_float(in, 15), optional_float(in, 17)};
            m.tiling = static_cast<anti_tiling>(in.number<i32>(19));
            m.kind = static_cast<material_kind>(in.number<i32>(20));
            m.tiles_per_metre = optional_float(in, 21);
            if (in.number<bool>(23))
                m.steep = catalog_steep{in.number<u16>(24), optional_float(in, 25), optional_float(in, 27)};
        }
        for (auto n = in.count(29); n != 0; --n) {
            auto& a = data.archetypes.emplace_back();
            a.key = required_row(in.string(30));
            if (!data.archetype_index.emplace(required_row(ordinal_key(a.key)), data.archetypes.size() - 1).second)
                return false;
            a.source_name = required_row(in.string(31));
            a.is_file = in.number<bool>(32);
            a.id = in.string(33);
            a.name = in.string(34);
            a.mesh_ref = in.string(35);
            a.lod_mesh_ref = in.string(36);
            a.size_x = in.number<i32>(37);
            a.size_z = in.number<i32>(38);
            a.collision = static_cast<collision_kind>(in.number<i32>(39));
            a.is_roof = in.number<bool>(40);
            a.interactive = in.number<bool>(41);
            a.yaw_offset_degrees = in.number<float>(42);
            a.tags = in.tags(43);
            read_list(in, 45, a.walk_surfaces, [&] {
                return catalog_surface{in.number<float>(48), optional_float(in, 49), optional_float(in, 51),
                                       optional_float(in, 53), optional_float(in, 55)};
            });
            a.collision_height = optional_float(in, 57);
            read_list(in, 59, a.collision_boxes, [&] {
                return catalog_box{in.number<float>(62), in.number<float>(63), in.number<float>(64),
                                   in.number<float>(65), in.number<float>(66), in.number<float>(67),
                                   in.number<float>(68)};
            });
        }
        if (!in.done())
            return false;
        value.rows_ = std::move(data);
        value.origin_ = catalog_block::origin::effective;
        return true;
    } catch (const invalid_manifest_row&) {
        return false;
    }
}

} // namespace khaoz::worlddata::tiles
