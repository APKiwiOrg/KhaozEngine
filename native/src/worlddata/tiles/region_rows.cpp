#include "region_rows.hpp"

#include "../json/utf16_text.hpp"
#include "layer_list.hpp"
#include "region_draft.hpp"
#include "region_things.hpp"
#include "row_codec.hpp"

#include <algorithm>
#include <cstddef>
#include <stdexcept>
#include <tuple>

namespace khaoz::worlddata::tiles {
namespace {

using namespace row_codec;

template <class Visit> void covered_layers(auto& plane, const Visit& visit) {
    if (plane.coverage > region_plane::full)
        throw invalid_manifest_row{};
    each_layer([&](layer_row row, auto values) {
        if (row.covered_by(plane))
            visit(row.field, plane.*values);
    });
}

bool pairs_up(std::u16string_view units) noexcept {
    constexpr auto high = [](char16_t unit) { return unit >= 0xd800U && unit <= 0xdbffU; };
    constexpr auto low = [](char16_t unit) { return unit >= 0xdc00U && unit <= 0xdfffU; };
    for (std::size_t index = 0; index < units.size(); ++index) {
        if (high(units[index])) {
            ++index;
            if (index == units.size() || !low(units[index]))
                return false;
        } else if (low(units[index])) {
            return false;
        }
    }
    return true;
}

void write_text(writer& out, u32 id, text_ref text) {
    const auto* units = text.units();
    if (!units) {
        out.string(id, std::nullopt);
    } else if (pairs_up(*units)) {
        std::string bytes;
        bytes.reserve(units->size());
        json::append_utf8(bytes, *units);
        out.string(id, manifest_text(std::move(bytes)));
    } else {
        out.string(id, manifest_text(std::u16string(*units)));
    }
}

void write_tags(writer& out, u32 id, tags_ref tags) {
    out.tag_count(id, tags ? std::optional(narrow(tags.size())) : std::nullopt);
    for (const auto tag : tags.texts())
        write_text(out, id + 1, tag);
}

/// Refuses invalid plane rows before a comparison can short circuit.
void require_rows(const region_block& body) {
    if (body.planes.empty())
        throw invalid_manifest_row{};
    static_cast<void>(narrow(body.planes.size()));
    for (const auto& plane : body.planes)
        covered_layers(plane, [](u32, const auto& values) {
            if (values)
                static_cast<void>(layer_bytes(*values));
        });
}

bool same_plane(const region_plane& lhs, const region_plane& rhs) {
    bool same = lhs.coverage == rhs.coverage;
    each_layer(
        [&](layer_row row, auto values) { same = same && (!row.covered_by(lhs) || lhs.*values == rhs.*values); });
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

/// Reads the rows of a body. The caller adds the layers of each plane, whose coverage has been read.
template <class AddLayers>
bool decode_rows(std::string_view bytes, region_block& value, std::uint64_t& revision, const AddLayers& add_layers) {
    try {
        reader in(bytes);
        region_draft decoded;
        decoded.coord = {in.number<i32>(1), in.number<i32>(2)};
        const auto observed = in.number<std::uint64_t>(3);
        const auto planes = in.count(4);
        for (u32 index = 0; index < planes; ++index) {
            auto& plane = decoded.planes.emplace_back();
            plane.coverage = in.number<u8>(5);
            add_layers(in, index, plane);
        }
        decoded.objects_covered = in.number<bool>(12);
        if (decoded.objects_covered) {
            for (auto n = in.count(13); n != 0; --n) {
                if (!in.number<bool>(14))
                    return false;
                decoded.objects.push_back({in.number<i64>(15), in.string(16), in.number<i32>(17), in.number<i32>(18),
                                           in.number<i32>(19), in.number<i32>(20), in.tags(21)});
            }
        }
        decoded.markers_covered = in.number<bool>(23);
        if (decoded.markers_covered) {
            for (auto n = in.count(24); n != 0; --n) {
                if (!in.number<bool>(25))
                    return false;
                decoded.markers.push_back(
                    {in.string(26), in.number<i32>(27), in.number<i32>(28), in.number<i32>(29), in.tags(30)});
            }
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

} // namespace

bool canonical_writable(const region_block& value) {
    return value.objects_covered && value.markers_covered && !value.planes.empty() &&
           std::ranges::all_of(value.planes,
                               [](const region_plane& plane) { return plane.coverage == region_plane::full; });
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
        covered_layers(plane, [&](u32 id, const auto& data) { out.layer(id, data); });
    }
    out.number(12, value.objects_covered);
    if (value.objects_covered) {
        out.number(13, narrow(object_count(value)));
        for (std::size_t slot = 0; slot < object_count(value); ++slot) {
            const auto item = borrowed(object_in(value, slot));
            out.number(14, true);
            out.number(15, item.id);
            write_text(out, 16, item.archetype_id);
            out.number(17, item.x);
            out.number(18, item.z);
            out.number(19, item.plane);
            out.number(20, item.rotation);
            write_tags(out, 21, item.tags);
        }
    }
    out.number(23, value.markers_covered);
    if (value.markers_covered) {
        out.number(24, narrow(marker_count(value)));
        for (std::size_t slot = 0; slot < marker_count(value); ++slot) {
            const auto item = borrowed(marker_in(value, slot));
            out.number(25, true);
            write_text(out, 26, item.name);
            out.number(27, item.x);
            out.number(28, item.z);
            out.number(29, item.plane);
            write_tags(out, 30, item.tags);
        }
    }
    return out.finish();
}

bool same_region_rows(const region_block& lhs, const region_block& rhs) {
    require_rows(lhs);
    require_rows(rhs);
    return lhs.coord == rhs.coord && std::ranges::equal(lhs.planes, rhs.planes, same_plane) &&
           lhs.objects_covered == rhs.objects_covered &&
           (!lhs.objects_covered || same_items(lhs.objects, rhs.objects, same_object)) &&
           lhs.markers_covered == rhs.markers_covered &&
           (!lhs.markers_covered || same_items(lhs.markers, rhs.markers, same_marker));
}

bool decode_region_rows(std::string_view bytes, region_block& value, std::uint64_t& revision) {
    return decode_rows(bytes, value, revision, [](reader& in, std::size_t, region_plane& plane) {
        covered_layers(plane, [&]<typename T>(u32 id, std::optional<layer<T>>& data) {
            if (const auto payload = in.layer(id))
                data = decode_layer<T>(*payload);
        });
    });
}

bool decode_shared_region_rows(std::string_view bytes, std::span<const region_plane> planes, region_block& value,
                               std::uint64_t& revision) {
    region_block decoded;
    // With its layers a region has to fit the 32 bits that count rows, or nobody could read it back.
    auto size = bytes.size();
    const auto share = [&](reader&, std::size_t index, region_plane& plane) {
        if (index >= planes.size() || plane.coverage != planes[index].coverage)
            throw invalid_manifest_row{};
        plane = planes[index];
        covered_layers(
            plane, [&](u32, const auto& values) { size += field_header_size + (values ? layer_bytes(*values) : 0); });
        static_cast<void>(narrow(size));
    };
    if (!decode_rows(bytes, decoded, revision, share) || decoded.planes.size() != planes.size())
        return false;
    value = std::move(decoded);
    return true;
}

} // namespace khaoz::worlddata::tiles
