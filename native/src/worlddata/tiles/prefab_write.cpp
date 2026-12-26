#include "prefab_write.hpp"

#include "../common/base64.hpp"
#include "row_codec.hpp"

#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

using row_codec::reader;
using i32 = std::int32_t;

constexpr std::array<std::string_view, layer_names.size()> member_names{
    "heightsRelative", "underlay", "overlay", "overlayShape", "overlayRotation", "settings"};
/// The bytes of one element of each layer.
constexpr std::array<std::size_t, layer_names.size()> element_bytes{2, 2, 2, 1, 1, 1};

prefab_plane read_plane(reader& in) {
    prefab_plane plane;
    for (std::uint32_t i = 0; i < plane.layers.size(); ++i) {
        const auto layer = in.layer(187 + i);
        if (layer && layer->size() % element_bytes[i] != 0)
            throw invalid_manifest_row{};
        plane.layers[i] = layer;
    }
    return plane;
}

prefab_object read_object(reader& in) {
    return {in.string(196),      in.number<i32>(197), in.number<i32>(198), in.number<i32>(199),
            in.number<i32>(200), in.number<i32>(201), in.number<i32>(202), in.tags(203)};
}

manifest_marker read_marker(reader& in) {
    return {in.string(208), in.number<i32>(209), in.number<i32>(210), in.number<i32>(211), in.tags(212)};
}

/// The field that says whether the list is there. Its count and the presence of each entry have the next two.
template <class Item, class Read>
void read_list(reader& in, std::uint32_t field, std::optional<std::vector<std::optional<Item>>>& list,
               const Read& read) {
    if (!in.number<bool>(field))
        return;
    auto& items = list.emplace();
    for (auto left = in.count(field + 1); left != 0; --left) {
        auto& item = items.emplace_back();
        if (in.number<bool>(field + 2))
            item = read(in);
    }
}

/// A null list leaves its member out, and a null entry is null.
template <class Item, class Write>
void write_list(json::writer& out, std::string_view name, const std::optional<std::vector<std::optional<Item>>>& list,
                const Write& write) {
    if (!list)
        return;
    out.name(name);
    out.begin_array();
    for (const auto& item : *list) {
        if (!item) {
            out.value(nullptr);
            continue;
        }
        out.begin_object();
        write(*item);
        out.end_object();
    }
    out.end_array();
}

} // namespace

bool decode_prefab_rows(std::string_view bytes, prefab& value) {
    try {
        reader in(bytes);
        prefab decoded;
        decoded.name = in.string(180);
        decoded.width = in.number<i32>(181);
        decoded.height = in.number<i32>(182);
        decoded.plane_count = in.number<i32>(183);
        read_list(in, 184, decoded.planes, read_plane);
        read_list(in, 193, decoded.objects, read_object);
        read_list(in, 205, decoded.markers, read_marker);
        if (!in.done())
            return false;
        value = std::move(decoded);
        return true;
    } catch (const invalid_manifest_row&) {
        return false;
    }
}

std::string write_prefab_file(const prefab& value, refusal_detail& error) {
    if (!value.planes)
        refuse_write(error, KHAOZ_TILES_WRITE_PREFAB_PLANES_MISSING);
    return json::writer::write({.indented = true}, [&](json::writer& out) {
        out.begin_object();
        write_member(out, "name", value.name);
        write_member(out, "width", value.width);
        write_member(out, "height", value.height);
        write_member(out, "planeCount", value.plane_count);
        write_list(out, "planes", value.planes, [&](const prefab_plane& plane) {
            for (std::size_t i = 0; i < plane.layers.size(); ++i)
                if (const auto& layer = plane.layers[i])
                    write_member(out, member_names[i], encode_base64(*layer));
        });
        write_list(out, "objects", value.objects, [&](const prefab_object& object) {
            write_member(out, "archetypeId", object.archetype_id);
            write_place(out, object);
            write_member(out, "rotation", object.rotation);
            write_member(out, "sizeX", object.size_x);
            write_member(out, "sizeZ", object.size_z);
            write_member(out, "tags", object.tags);
        });
        write_list(out, "markers", value.markers, [&](const manifest_marker& marker) {
            write_member(out, "name", marker.name);
            write_place(out, marker);
            write_member(out, "tags", marker.tags);
        });
        out.end_object();
    });
}

} // namespace khaoz::worlddata::tiles
