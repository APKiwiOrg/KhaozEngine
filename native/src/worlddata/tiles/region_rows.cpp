#include "region_rows.hpp"

#include "../json/utf16_text.hpp"
#include "layer_list.hpp"
#include "region_things.hpp"
#include "row_codec.hpp"

#include <cstddef>

namespace khaoz::worlddata::tiles {
namespace {

using namespace row_codec;

void write_text(writer& out, u32 id, text_ref text) {
    const auto* units = text.units();
    if (!units) {
        out.string(id, std::nullopt);
    } else if (json::pairs_up(*units)) {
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

} // namespace

std::string encode_region_rows(const region_block& value) {
    writer out;
    out.number(1, value.coord.rx);
    out.number(2, value.coord.rz);
    out.number(3, value.generation());
    if (value.planes.empty())
        throw invalid_manifest_row{};
    out.number(4, narrow(value.planes.size()));
    for (const auto& plane : value.planes) {
        out.number(5, region_plane::full);
        each_layer([&](layer_row row, auto member) { out.layer(row.field, plane.*member); });
    }
    out.number(12, true);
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
    out.number(23, true);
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
    return out.finish();
}

} // namespace khaoz::worlddata::tiles
