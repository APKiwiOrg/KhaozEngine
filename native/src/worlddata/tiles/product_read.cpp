#include "product_read.hpp"

#include "abi/utf8.hpp"
#include "version_facts.hpp"

#include <algorithm>
#include <bit>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

using resident_order = std::vector<region_coord>;

product_check deny(khaoz_tiles_admission_reason reason, std::string_view field = {},
                   std::optional<region_coord> region = std::nullopt) {
    product_check result;
    result.reason = reason;
    result.region = region;
    result.field = field;
    return result;
}

product_check uncovered(region_coord region, std::string_view field, std::optional<std::int32_t> plane = std::nullopt) {
    auto result = deny(KHAOZ_TILES_UNCOVERED_FIELD, field, region);
    result.plane = plane;
    return result;
}

// A full patch rebuilds the list from unique resident rows, so a repeated key cannot be published.
bool lists_the_residents(const resident_order& order, const admission& state) {
    const auto resident = [&](region_coord coord) {
        const auto found = state.regions.find(tile_key(region_kind, coord));
        return found != state.regions.end() && found->second.membership == KHAOZ_TILES_RESIDENT;
    };
    const auto residents = std::ranges::count_if(
        state.regions, [](const auto& entry) { return entry.second.membership == KHAOZ_TILES_RESIDENT; });
    return std::cmp_equal(order.size(), residents) && std::ranges::all_of(order, resident);
}

product_check check_resident(const version& snapshot, region_coord coord, const coverage& fields) {
    const auto* body = find_region(snapshot, coord);
    if (!body)
        return uncovered(coord, "region");
    if (!fields.objects || !body->objects_covered)
        return uncovered(coord, "objects");
    if (!fields.markers || !body->markers_covered)
        return uncovered(coord, "markers");
    const auto planes = std::max(fields.planes.size(), body->planes.size());
    for (std::size_t plane = 0; plane < planes; ++plane) {
        const bool captured = plane < fields.planes.size() && plane < body->planes.size();
        const unsigned held = captured ? unsigned{fields.planes[plane]} & body->planes[plane].coverage : 0U;
        if (const unsigned missing = region_plane::full & ~held; missing != 0)
            return uncovered(coord, layer_names.at(static_cast<std::size_t>(std::countr_zero(missing))),
                             static_cast<std::int32_t>(plane));
    }
    return {};
}

product_check find_gap(const version& snapshot, const admission& state) {
    if (!state.all_residents)
        return deny(KHAOZ_TILES_INCOMPLETE_SCOPE, "residents");
    if (!state.header)
        return deny(KHAOZ_TILES_INCOMPLETE_SCOPE, "header");
    if (!tile_part<manifest>(snapshot, geometry_kind))
        return deny(KHAOZ_TILES_INCOMPLETE_SCOPE, "geometry");
    const auto* order = tile_part<resident_order>(snapshot, order_kind);
    if (!order || !lists_the_residents(*order, state))
        return deny(KHAOZ_TILES_INCOMPLETE_SCOPE, "order");

    for (const auto& [key, fields] : state.regions) {
        const region_coord coord{key.x, key.z};
        if (fields.membership == KHAOZ_TILES_UNKNOWN)
            return deny(KHAOZ_TILES_INCOMPLETE_SCOPE, "membership", coord);
        if (fields.membership != KHAOZ_TILES_RESIDENT)
            continue;
        if (const auto gap = check_resident(snapshot, coord, fields); gap.reason)
            return gap;
    }
    return {};
}

template <class T> const T& admitted(const T* block) {
    if (!block)
        throw std::logic_error("A product view needs an admitted version");
    return *block;
}

std::int32_t checked_edge(std::int32_t origin, std::int32_t size, khaoz_tiles_outcome_field field,
                          std::optional<region_coord> region, product_outcome& outcome) noexcept {
    const auto edge = far_edge(origin, size);
    if (!edge)
        fail(outcome, {KHAOZ_TILES_OUTCOME_INVALID_OPERATION, KHAOZ_TILES_PARAMETER_NONE, field, region, std::nullopt,
                       std::nullopt});
    return edge.value_or(0);
}

/// Reads well-formed UTF-8 one UTF-16 unit at a time.
class unit_reader {
  public:
    explicit unit_reader(std::string_view bytes) noexcept : bytes_(bytes) {}

    /// Nothing at the end.
    [[nodiscard]] std::optional<char16_t> next() noexcept {
        if (const auto low = std::exchange(low_, char16_t{0}); low != 0)
            return low;
        if (bytes_.empty())
            return std::nullopt;
        const auto lead = static_cast<unsigned char>(bytes_.front());
        const std::size_t width = lead < 0x80U ? 1 : lead < 0xe0U ? 2 : lead < 0xf0U ? 3 : 4;
        unsigned scalar = width == 1 ? lead : lead & (0x7fU >> width);
        for (std::size_t i = 1; i < width; ++i)
            scalar = (scalar << 6U) | (static_cast<unsigned char>(bytes_[i]) & 0x3fU);
        bytes_.remove_prefix(width);
        if (scalar <= 0xffffU)
            return static_cast<char16_t>(scalar);
        const auto pair = scalar - 0x10000U;
        low_ = static_cast<char16_t>(0xdc00U + (pair & 0x3ffU));
        return static_cast<char16_t>(0xd800U + (pair >> 10U));
    }

  private:
    std::string_view bytes_;
    /// The second unit of the last scalar, or zero.
    char16_t low_ = 0;
};

/// FNV-1a over whole units.
class unit_hash {
  public:
    void add(char16_t unit) noexcept { state_ = (state_ ^ unit) * 0x100000001b3U; }
    [[nodiscard]] std::size_t value() const noexcept { return static_cast<std::size_t>(state_); }

  private:
    std::uint64_t state_ = 0xcbf29ce484222325U;
};

} // namespace

bool utf8_key::operator==(std::u16string_view units) const noexcept {
    unit_reader own(bytes);
    for (const auto unit : units)
        if (own.next() != unit)
            return false;
    return !own.next();
}

std::size_t ordinal_hash::operator()(std::u16string_view units) const noexcept {
    unit_hash hash;
    for (const auto unit : units)
        hash.add(unit);
    return hash.value();
}

std::size_t ordinal_hash::operator()(utf8_key key) const noexcept {
    unit_hash hash;
    unit_reader units(key.bytes);
    while (const auto unit = units.next())
        hash.add(*unit);
    return hash.value();
}

product_check check_complete(const version& snapshot, const admission& state) {
    if (snapshot.remembers(version_fact::complete))
        return {};
    const auto gap = find_gap(snapshot, state);
    if (!gap.reason)
        snapshot.remember(version_fact::complete);
    return gap;
}

product_check admit_product(const version& snapshot, const khaoz_tiles_read_context& context, product_need need) {
    const auto* state = admission_of(snapshot);
    if (!state || state->family != family::tiles)
        return deny(KHAOZ_TILES_WRONG_FAMILY);
    if (state->lineage != context.expected_lineage)
        return deny(KHAOZ_TILES_WRONG_LINEAGE);
    if (const auto gap = check_complete(snapshot, *state); gap.reason)
        return gap;

    if (need != product_need::world) {
        if (!catalog(snapshot))
            return deny(KHAOZ_TILES_CATALOG_UNAVAILABLE);
        if (state->binding != context.expected_binding)
            return deny(KHAOZ_TILES_WRONG_BINDING);
    }
    if (need == product_need::clearance && !state->clearance)
        return deny(KHAOZ_TILES_INCOMPLETE_SCOPE, "clearance");

    product_check ok;
    ok.value.generation = snapshot.generation();
    ok.value.admitted = 1;
    return ok;
}

const region_block* product_view::resident(region_coord coord) const {
    auto& body = seen.at(coord).body;
    if (!body)
        body = find_region(*snapshot, coord);
    return *body;
}

std::uint32_t product_view::membership(region_coord coord) const {
    auto& known = seen.at(coord).membership;
    if (!known) {
        const auto found = state->regions.find(tile_key(region_kind, coord));
        known = found == state->regions.end() ? std::uint32_t{KHAOZ_TILES_ABSENT} : found->second.membership;
    }
    return *known;
}

product_view product_view_of(const version& snapshot, product_need need) {
    const auto& geometry = admitted(tile_part<manifest>(snapshot, geometry_kind));
    product_view view{&snapshot,
                      &admitted(admission_of(snapshot)),
                      {geometry.tile_size, geometry.plane_count, geometry.plane_height},
                      admitted(tile_part<resident_order>(snapshot, order_kind)),
                      nullptr,
                      nullptr,
                      {}};
    if (need != product_need::world)
        view.catalog = &admitted(catalog(snapshot)).rows();
    if (need == product_need::clearance) {
        const auto* settings = tile_part<manifest>(snapshot, clearance_kind);
        view.clearance = settings && settings->clearance ? &*settings->clearance : nullptr;
    }
    return view;
}

const catalog_material* find_material(const catalog_data& rows, std::uint16_t key) {
    const auto found = rows.material_index.find(key);
    return found == rows.material_index.end() ? nullptr : &rows.materials.at(found->second);
}

const catalog_archetype* find_archetype(const catalog_data& rows, const nullable_manifest_text& key) {
    if (!key)
        return nullptr;
    const auto& index = rows.archetype_index;
    auto found = index.end();
    if (const auto* units = std::get_if<std::u16string>(&*key)) {
        if (!units->empty())
            found = index.find(*units);
    } else if (const auto& bytes = file_text(*key); !bytes.empty() && abi::valid_utf8(bytes)) {
        found = index.find(utf8_key{bytes});
    }
    return found == index.end() ? nullptr : &rows.archetypes.at(found->second);
}

void fail(product_outcome& outcome, const product_outcome& next) noexcept {
    if (!outcome.failed())
        outcome = next;
}

void fail_argument(product_outcome& outcome, khaoz_tiles_outcome_parameter parameter,
                   std::optional<std::int32_t> plane) noexcept {
    fail(outcome, {KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE, parameter, KHAOZ_TILES_OUTCOME_FIELD_NONE, std::nullopt,
                   plane, std::nullopt});
}

bool check_plane(const product_view& view, std::int32_t plane, product_outcome& outcome) noexcept {
    // The managed check compares as unsigned, so a negative PlaneCount admits every non-negative plane.
    if (static_cast<std::uint32_t>(plane) < static_cast<std::uint32_t>(view.geometry.plane_count))
        return true;
    fail_argument(outcome, KHAOZ_TILES_PARAMETER_PLANE, plane);
    return false;
}

const region_plane* plane_at(const region_block& body, std::int32_t plane, product_outcome& outcome) noexcept {
    const auto slot = static_cast<std::size_t>(plane);
    if (slot < body.planes.size())
        return &body.planes[slot];
    fail(outcome, {KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE, KHAOZ_TILES_PARAMETER_P, KHAOZ_TILES_OUTCOME_FIELD_NONE,
                   body.coord, plane, std::nullopt});
    return nullptr;
}

bool check_element(const region_block& body, std::int32_t plane, khaoz_tiles_outcome_field layer, std::int32_t index,
                   std::size_t count, product_outcome& outcome) noexcept {
    if (static_cast<std::size_t>(index) < count)
        return true;
    fail(outcome, {KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE, KHAOZ_TILES_PARAMETER_NONE, layer, body.coord, plane,
                   static_cast<std::uint32_t>(index)});
    return false;
}

std::optional<std::int16_t> stored_height(const region_block& body, std::int32_t plane, std::int32_t index,
                                          product_outcome& outcome) noexcept {
    const auto* data = plane_at(body, plane, outcome);
    if (!data || !data->heights ||
        !check_element(body, plane, KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS, index, data->heights->size(), outcome))
        return std::nullopt;
    return (*data->heights)[static_cast<std::size_t>(index)];
}

const region_object* object_at(const region_block& body, std::size_t slot, product_outcome& outcome) noexcept {
    const auto* item = slot < body.objects.size() ? &body.objects[slot] : nullptr;
    if (item && *item)
        return &**item;
    fail(outcome, {item ? KHAOZ_TILES_OUTCOME_NULL_REFERENCE : KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE,
                   KHAOZ_TILES_PARAMETER_NONE, KHAOZ_TILES_OUTCOME_FIELD_OBJECTS, body.coord, std::nullopt,
                   static_cast<std::uint32_t>(slot)});
    return nullptr;
}

std::int32_t local_index(tile_coord tile) noexcept {
    return floor_mod(tile.z, region_edge) * region_edge + floor_mod(tile.x, region_edge);
}

std::int32_t rect_x1(const tile_rect& rect, std::optional<region_coord> region, product_outcome& outcome) noexcept {
    return checked_edge(rect.x, rect.width, KHAOZ_TILES_OUTCOME_FIELD_X_FAR_EDGE, region, outcome);
}

std::int32_t rect_z1(const tile_rect& rect, std::optional<region_coord> region, product_outcome& outcome) noexcept {
    return checked_edge(rect.z, rect.height, KHAOZ_TILES_OUTCOME_FIELD_Z_FAR_EDGE, region, outcome);
}

} // namespace khaoz::worlddata::tiles
