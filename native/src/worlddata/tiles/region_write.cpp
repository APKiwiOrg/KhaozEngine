#include "region_write.hpp"

#include "layer_list.hpp"
#include "region_things.hpp"
#include "tile_math.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <span>
#include <tuple>
#include <type_traits>
#include <utility>
#include <vector>

namespace khaoz::worlddata::tiles {
namespace {

static_assert(std::endian::native == std::endian::little, "A file holds the bytes of a layer as they are");

using plane_bytes = std::array<std::optional<byte_span>, layer_names.size()>;

/// The layers of a plane that a file holds. A layer of zeros is left out, except heights above the ground, where no
/// heights mean the ground plus a lift.
plane_bytes authored_layers(const region_plane& plane, bool ground) {
    plane_bytes bytes;
    each_layer([&](layer_row row, auto values) {
        const auto& layer = plane.*values;
        const bool heights = std::is_same_v<decltype(values), decltype(&region_plane::heights)>;
        if (!layer || ((ground || !heights) && std::ranges::all_of(*layer, [](auto value) { return value == 0; })))
            return;
        const auto slot = static_cast<std::size_t>(std::countr_zero(row.bit));
        bytes[slot] = std::as_bytes(std::span(layer->data(), layer->size()));
    });
    return bytes;
}

auto position(const auto& item) { return std::tie(item.plane, item.z, item.x); }

bool goes_before(const object_ref& lhs, const object_ref& rhs) {
    return std::pair(position(lhs), lhs.id) < std::pair(position(rhs), rhs.id);
}

/// Names go by UTF-16 units, and no name goes first.
bool goes_before(const marker_ref& lhs, const marker_ref& rhs) {
    if (position(lhs) != position(rhs))
        return position(lhs) < position(rhs);
    if (!lhs.name || !rhs.name)
        return !lhs.name && rhs.name;
    return ordinal_key(lhs.name) < ordinal_key(rhs.name);
}

/// The items of a list in the order of a file. Equal ones stay as they were added.
template <class Held> auto in_file_order(std::size_t count, Held held_in) {
    std::vector<decltype(borrowed(held_in(std::size_t{0})))> order;
    order.reserve(count);
    for (std::size_t slot = 0; slot < count; ++slot) {
        order.push_back(borrowed(held_in(slot)));
    }
    std::ranges::stable_sort(order, [](const auto& lhs, const auto& rhs) { return goes_before(lhs, rhs); });
    return order;
}

auto object_slots(const region_block& body) {
    return [&body](std::size_t slot) { return object_in(body, slot); };
}

auto marker_slots(const region_block& body) {
    return [&body](std::size_t slot) { return marker_in(body, slot); };
}

/// The rules of a load, asked before the save.
struct region_rules {
    const region_block& body;
    std::int32_t planes;
    refusal_detail& error;

    [[noreturn]] void refuse(khaoz_tiles_refusal_reason reason) const {
        name_region(error, body.coord);
        refuse_write(error, reason);
    }

    [[noreturn]] void refuse(khaoz_tiles_write_reason reason) const {
        name_region(error, body.coord);
        refuse_write(error, reason);
    }

    void check() const {
        if (planes < 0 || body.planes.size() != static_cast<std::size_t>(planes)) {
            error.actual_plane_count = static_cast<std::int32_t>(body.planes.size());
            error.expected_plane_count = planes;
            refuse(KHAOZ_TILES_REASON_REGION_PLANE_COUNT_MISMATCH);
        }
        check_items(object_count(body), object_slots(body));
        check_items(marker_count(body), marker_slots(body));
    }

  private:
    template <class Held> void check_items(std::size_t count, Held held_in) const {
        constexpr bool object = std::is_same_v<decltype(held_in(std::size_t{0})), object_handle>;
        const auto x = wrap_multiply(body.coord.rx, region_edge), z = wrap_multiply(body.coord.rz, region_edge);
        const auto east = far_edge(x, region_edge), north = far_edge(z, region_edge);
        for (std::size_t i = 0; i < count; ++i) {
            // The last region of the tile coordinates ends past them, so no item can be in it.
            if (!east || !north)
                refuse(KHAOZ_TILES_WRITE_REGION_PAST_LAST_TILE);
            const auto item = borrowed(held_in(i));
            const bool outside = item.x < x || item.x >= *east || item.z < z || item.z >= *north;
            if (!outside && item.plane >= 0 && item.plane < planes)
                continue;
            name_item(item);
            if (outside) {
                error.tile_x = item.x;
                error.tile_z = item.z;
                error.tile_plane = item.plane;
                refuse(object ? KHAOZ_TILES_REASON_REGION_OBJECT_OUTSIDE_BOUNDS
                              : KHAOZ_TILES_REASON_REGION_MARKER_OUTSIDE_BOUNDS);
            }
            error.plane = item.plane;
            error.plane_count = planes;
            refuse(object ? KHAOZ_TILES_REASON_REGION_OBJECT_PLANE_OUTSIDE_RANGE
                          : KHAOZ_TILES_REASON_REGION_MARKER_PLANE_OUTSIDE_RANGE);
        }
    }

    void name_item(const object_ref& item) const {
        error.object_id = item.id;
        if (item.archetype_id)
            error.archetype_id = spelled_text(item.archetype_id);
    }

    void name_item(const marker_ref& item) const {
        if (item.name)
            error.marker_name = spelled_text(item.name);
    }
};

/// A region file has no empty tags.
void write_tags(json::writer& out, const tags_ref& tags) {
    if (tags.size() != 0)
        write_member(out, "tags", tags);
}

void write_plane(json::writer& out, const plane_bytes& layers) {
    if (std::ranges::none_of(layers, [](const auto& bytes) { return bytes.has_value(); })) {
        out.value(nullptr);
        return;
    }
    out.begin_object();
    for (std::size_t i = 0; i < layers.size(); ++i)
        if (const auto& bytes = layers[i]) {
            out.name(layer_names[i]);
            out.base64_value(*bytes, json::base64_form::string);
        }
    out.end_object();
}

bool same_layers(const plane_bytes& authored, const plane_bytes& read) {
    return std::ranges::equal(authored, read, [](const auto& first, const auto& second) {
        if (!first || !second)
            return !first && !second;
        return std::ranges::equal(*first, *second);
    });
}

bool same_name(text_ref authored, text_ref read, bool defaults_empty) {
    return (defaults_empty || static_cast<bool>(authored) == static_cast<bool>(read)) &&
           spelled_text(authored) == spelled_text(read);
}

bool same_tags(const tags_ref& authored, const tags_ref& read) {
    return authored.size() == read.size() && std::ranges::equal(authored.texts(), read.texts(), [](auto lhs, auto rhs) {
               return same_name(lhs, rhs, false);
           });
}

void write_region(json::writer& out, const region_block& body) {
    out.begin_object();
    write_member(out, "rx", body.coord.rx);
    write_member(out, "rz", body.coord.rz);
    out.name("planes");
    out.begin_array();
    for (std::size_t i = 0; i < body.planes.size(); ++i)
        write_plane(out, authored_layers(body.planes[i], i == 0));
    out.end_array();
    out.name("objects");
    out.begin_array();
    for (const auto& object : in_file_order(object_count(body), object_slots(body))) {
        out.begin_object();
        write_member(out, "id", object.id);
        write_member(out, "archetypeId", object.archetype_id);
        write_place(out, object);
        write_member(out, "rotation", static_cast<std::int32_t>(static_cast<std::uint32_t>(object.rotation) & 3U));
        write_tags(out, object.tags);
        out.end_object();
    }
    out.end_array();
    out.name("markers");
    out.begin_array();
    for (const auto& marker : in_file_order(marker_count(body), marker_slots(body))) {
        out.begin_object();
        write_member(out, "name", marker.name);
        write_place(out, marker);
        write_tags(out, marker.tags);
        out.end_object();
    }
    out.end_array();
    out.end_object();
}

} // namespace

std::string write_region_text(const region_block& body) {
    return json::writer::write({}, [&](json::writer& out) { write_region(out, body); });
}

digest256 hash_region_text(const region_block& body) {
    sha256_stream hash;
    json::writer::write_to(
        {}, [&](json::writer& out) { write_region(out, body); },
        [&](std::string_view chunk) { hash.append(std::as_bytes(std::span(chunk))); });
    return hash.digest();
}

namespace {

const region_block& checked_region(const version& snapshot, region_coord key, refusal_detail& error) {
    require_covered(snapshot, KHAOZ_TILES_REGION, error, key);
    const auto* geometry = tile_part<manifest>(snapshot, geometry_kind);
    if (!geometry) {
        error.admission_reason = KHAOZ_TILES_INCOMPLETE_SCOPE;
        throw write_refused{};
    }
    const auto* body = find_region(snapshot, key);
    if (!body)
        throw std::logic_error("A resident region has no body");
    region_rules{*body, geometry->plane_count, error}.check();
    return *body;
}

} // namespace

void check_region_write(const version& snapshot, region_coord key, refusal_detail& error) {
    static_cast<void>(checked_region(snapshot, key, error));
}

std::string write_region_file(const version& snapshot, region_coord key, refusal_detail& error) {
    return write_region_text(checked_region(snapshot, key, error));
}

bool matches_region_read_back(const region_block& authored, const region_block& read) {
    if (authored.coord != read.coord || authored.planes.size() != read.planes.size() ||
        object_count(authored) != object_count(read) || marker_count(authored) != marker_count(read))
        return false;
    for (std::size_t index = 0; index < authored.planes.size(); ++index)
        if (!same_layers(authored_layers(authored.planes[index], index == 0),
                         authored_layers(read.planes[index], index == 0)))
            return false;

    const auto objects = in_file_order(object_count(authored), object_slots(authored));
    for (std::size_t index = 0; index < objects.size(); ++index) {
        const auto& item = objects[index];
        const auto decoded = borrowed(object_in(read, index));
        const auto rotation = static_cast<std::int32_t>(static_cast<std::uint32_t>(item.rotation) & 3U);
        if (item.id != decoded.id || position(item) != position(decoded) || rotation != decoded.rotation ||
            !same_name(item.archetype_id, decoded.archetype_id, true) || !same_tags(item.tags, decoded.tags))
            return false;
    }

    const auto markers = in_file_order(marker_count(authored), marker_slots(authored));
    for (std::size_t index = 0; index < markers.size(); ++index) {
        const auto& item = markers[index];
        const auto decoded = borrowed(marker_in(read, index));
        if (position(item) != position(decoded) || !same_name(item.name, decoded.name, true) ||
            !same_tags(item.tags, decoded.tags))
            return false;
    }
    return true;
}

} // namespace khaoz::worlddata::tiles
