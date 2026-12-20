#include "region_rows.hpp"

#include "row_codec.hpp"

#include <algorithm>

namespace khaoz::worlddata::tiles {
namespace {

using namespace row_codec;

template <class Visit> void layers(auto& plane, const Visit& visit) {
    if (plane.coverage > region_plane::full)
        throw invalid_manifest_row{};
    if ((plane.coverage & 1U) != 0)
        visit(6, plane.heights);
    if ((plane.coverage & 2U) != 0)
        visit(7, plane.underlay);
    if ((plane.coverage & 4U) != 0)
        visit(8, plane.overlay);
    if ((plane.coverage & 8U) != 0)
        visit(9, plane.overlay_shape);
    if ((plane.coverage & 16U) != 0)
        visit(10, plane.overlay_rotation);
    if ((plane.coverage & 32U) != 0)
        visit(11, plane.settings);
}

} // namespace

bool canonical_writable(const region_block& value) {
    constexpr auto present = [](const auto& entry) { return entry.has_value(); };
    return value.objects_covered && value.markers_covered && !value.planes.empty() &&
           std::ranges::all_of(value.planes,
                               [](const region_plane& plane) { return plane.coverage == region_plane::full; }) &&
           std::ranges::all_of(value.objects, present) && std::ranges::all_of(value.markers, present);
}

std::string encode_region_rows(const region_block& value) {
    writer out;
    out.number(1, value.coord.rx);
    out.number(2, value.coord.rz);
    out.number(3, value.generation());
    if (value.planes.empty())
        throw invalid_manifest_row{};
    out.number(4, narrow(value.planes.size()));
    for (const auto& plane : value.planes) {
        out.number(5, plane.coverage);
        layers(plane, [&](u32 id, const auto& data) { out.layer(id, data); });
    }
    out.number(12, value.objects_covered);
    if (value.objects_covered) {
        out.number(13, narrow(value.objects.size()));
        for (const auto& item : value.objects) {
            out.number(14, item.has_value());
            if (!item)
                continue;
            out.number(15, item->id);
            out.string(16, item->archetype_id);
            out.number(17, item->x);
            out.number(18, item->z);
            out.number(19, item->plane);
            out.number(20, item->rotation);
            out.tags(21, item->tags);
        }
    }
    out.number(23, value.markers_covered);
    if (value.markers_covered) {
        out.number(24, narrow(value.markers.size()));
        for (const auto& item : value.markers) {
            out.number(25, item.has_value());
            if (!item)
                continue;
            out.string(26, item->name);
            out.number(27, item->x);
            out.number(28, item->z);
            out.number(29, item->plane);
            out.tags(30, item->tags);
        }
    }
    return out.finish();
}

bool decode_region_rows(std::string_view bytes, region_block& value, std::uint64_t& revision) {
    try {
        reader in(bytes);
        region_block decoded;
        decoded.coord = {in.number<i32>(1), in.number<i32>(2)};
        const auto observed = in.number<std::uint64_t>(3);
        for (auto n = in.count(4); n != 0; --n) {
            auto& plane = decoded.planes.emplace_back();
            plane.coverage = in.number<u8>(5);
            layers(plane, [&]<typename T>(u32 id, std::optional<std::vector<T>>& data) {
                if (const auto payload = in.layer(id))
                    data = layer_values<T>(*payload);
            });
        }
        decoded.objects_covered = in.number<bool>(12);
        if (decoded.objects_covered) {
            for (auto n = in.count(13); n != 0; --n) {
                auto& item = decoded.objects.emplace_back();
                if (in.number<bool>(14))
                    item = region_object{in.number<i64>(15), in.string(16),      in.number<i32>(17), in.number<i32>(18),
                                         in.number<i32>(19), in.number<i32>(20), in.tags(21)};
            }
        }
        decoded.markers_covered = in.number<bool>(23);
        if (decoded.markers_covered) {
            for (auto n = in.count(24); n != 0; --n) {
                auto& item = decoded.markers.emplace_back();
                if (in.number<bool>(25))
                    item = manifest_marker{in.string(26), in.number<i32>(27), in.number<i32>(28), in.number<i32>(29),
                                           in.tags(30)};
            }
        }
        if (!in.done() || decoded.planes.empty())
            return false;
        value = std::move(decoded);
        revision = observed;
        return true;
    } catch (const invalid_manifest_row&) {
        return false;
    }
}

} // namespace khaoz::worlddata::tiles
