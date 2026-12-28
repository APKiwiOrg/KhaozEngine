#include "tiles_region_rows.hpp"

#include "worlddata/tiles/layer_list.hpp"
#include "worlddata/tiles/region_draft.hpp"
#include "worlddata/tiles/region_things.hpp"
#include "worlddata/tiles/row_codec.hpp"

#include <algorithm>
#include <cstddef>
#include <stdexcept>
#include <tuple>

namespace khaoz::worlddata::tiles {
namespace {

using namespace row_codec;

/// Refuses invalid plane rows before a comparison can short circuit.
void require_rows(const region_block& body) {
    if (body.planes.empty())
        throw invalid_manifest_row{};
    static_cast<void>(narrow(body.planes.size()));
    for (const auto& plane : body.planes)
        each_layer([&](layer_row, auto member) {
            if (const auto& values = plane.*member)
                static_cast<void>(layer_bytes(*values));
        });
}

bool same_plane(const region_plane& lhs, const region_plane& rhs) {
    bool same = true;
    each_layer([&](layer_row, auto member) {
        const auto& left = lhs.*member;
        const auto& right = rhs.*member;
        same = same && (left.has_value() == right.has_value()) &&
               (!left || (right && (left->data() == right->data() || std::ranges::equal(*left, *right))));
    });
    return same;
}

bool same_tags(tags_ref lhs, tags_ref rhs) {
    return static_cast<bool>(lhs) == static_cast<bool>(rhs) && std::ranges::equal(lhs.texts(), rhs.texts(), same_text);
}

bool same_object(const object_ref& lhs, const object_ref& rhs) {
    return std::tie(lhs.id, lhs.x, lhs.z, lhs.plane, lhs.rotation) ==
               std::tie(rhs.id, rhs.x, rhs.z, rhs.plane, rhs.rotation) &&
           same_text(lhs.archetype_id, rhs.archetype_id) && same_tags(lhs.tags, rhs.tags);
}

bool same_marker(const marker_ref& lhs, const marker_ref& rhs) {
    return std::tie(lhs.x, lhs.z, lhs.plane) == std::tie(rhs.x, rhs.z, rhs.plane) && same_text(lhs.name, rhs.name) &&
           same_tags(lhs.tags, rhs.tags);
}

template <row_slot Slot, class Equal>
bool same_items(const row_list<Slot>& lhs, const row_list<Slot>& rhs, Equal equal) {
    if (lhs.is_same(rhs))
        return true;
    if (lhs.size() != rhs.size())
        return false;
    for (std::size_t slot = 0; slot < lhs.size(); ++slot)
        if (!equal(borrowed(region_handle(lhs, slot)), borrowed(region_handle(rhs, slot))))
            return false;
    return true;
}

} // namespace

bool decode_region_rows(std::string_view bytes, region_block& value, std::uint64_t& revision) {
    try {
        reader in(bytes);
        region_draft decoded;
        decoded.coord = {in.number<i32>(1), in.number<i32>(2)};
        const auto observed = in.number<std::uint64_t>(3);
        const auto planes = in.count(4);
        for (u32 index = 0; index < planes; ++index) {
            auto& plane = decoded.planes.emplace_back();
            if (in.number<u8>(5) != region_plane::full)
                return false;
            each_layer([&]<layer_element T>(layer_row row, std::optional<layer<T>> region_plane::* member) {
                if (const auto payload = in.layer(row.field))
                    plane.*member = decode_layer<T>(*payload);
            });
        }
        if (!in.number<bool>(12))
            return false;
        for (auto n = in.count(13); n != 0; --n) {
            if (!in.number<bool>(14))
                return false;
            decoded.objects.push_back({in.number<i64>(15), in.string(16), in.number<i32>(17), in.number<i32>(18),
                                       in.number<i32>(19), in.number<i32>(20), in.tags(21)});
        }
        if (!in.number<bool>(23))
            return false;
        for (auto n = in.count(24); n != 0; --n) {
            if (!in.number<bool>(25))
                return false;
            decoded.markers.push_back(
                {in.string(26), in.number<i32>(27), in.number<i32>(28), in.number<i32>(29), in.tags(30)});
        }
        if (!in.done() || decoded.planes.empty())
            return false;
        value = store_region(std::move(decoded));
        revision = observed;
        return true;
    } catch (const invalid_manifest_row&) {
        return false;
    } catch (const std::length_error&) {
        return false;
    }
}

bool same_region_rows(const region_block& lhs, const region_block& rhs) {
    require_rows(lhs);
    require_rows(rhs);
    return lhs.coord == rhs.coord && std::ranges::equal(lhs.planes, rhs.planes, same_plane) &&
           same_items(lhs.objects, rhs.objects, same_object) && same_items(lhs.markers, rhs.markers, same_marker);
}

} // namespace khaoz::worlddata::tiles
