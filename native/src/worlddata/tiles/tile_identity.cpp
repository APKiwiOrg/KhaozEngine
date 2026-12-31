#include "tile_identity.hpp"

#include "../json/dotnet_number_text.hpp"
#include "../json/utf16_text.hpp"
#include "catalog.hpp"
#include "common/fp_scope.hpp"
#include "product_read.hpp"
#include "region_source.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <concepts>

namespace khaoz::worlddata::tiles {
namespace {
template <class T> const T* part(const version& snapshot, tile_kind kind, region_coord coord = {}) {
    const auto* stored = dynamic_cast<const tile_block<T>*>(snapshot.find(tile_key(kind, coord)));
    return stored ? &stored->value : nullptr;
}

std::optional<std::u16string> ordinal(const nullable_manifest_text& value) {
    return value ? ordinal_key(*value) : std::nullopt;
}

template <class T, class Key> auto ordered(const std::vector<T>& rows, Key key) {
    std::vector<const T*> result;
    result.reserve(rows.size());
    for (const auto& row : rows)
        result.push_back(&row);
    std::stable_sort(result.begin(), result.end(), [&](auto a, auto b) { return key(*a) < key(*b); });
    return result;
}

class scheme_text {
    const fp::FpScope& scope;
    std::string data;
    void append(std::string_view value) { data += value; }
    void append(char value) { data += value; }
    void append(bool value) { data += value ? '1' : '0'; }
    template <std::integral T> void append(T value) { data += std::to_string(value); }
    void append(float value) {
        if (std::isnan(value))
            data += "NaN";
        else if (std::isinf(value))
            data += std::signbit(value) ? "-Infinity" : "Infinity";
        else
            json::append_number(scope, data, value);
    }
    void append(std::optional<float> value) {
        if (value)
            append(*value);
        else
            data += '-';
    }
    void append(const char* value) { data += value; }

  public:
    scheme_text(const fp::FpScope& active, std::string_view domain) : scope(active), data("ketw/") {
        data += domain;
        data += "2\n";
    }
    template <class... Args> void write(const Args&... args) { (append(args), ...); }
    void text(const nullable_manifest_text& value) {
        auto units = ordinal(value);
        if (!units) {
            data += "- ";
            return;
        }
        // The length counts the original units.
        write(units->size(), ':');
        json::append_utf8(data, *units);
        data += ' ';
    }
    void region(int32_t x, int32_t z, std::u16string_view hash) {
        write(x, ' ', z, ' ');
        json::append_utf8(data, hash);
        data += '\n';
    }
    digest256 digest() const { return sha256(std::as_bytes(std::span(data))); }
};

void material_line(scheme_text& text, const catalog_material& m) {
    text.write("m ", m.id, ' ');
    text.text(m.name);
    text.text(m.color);
    text.text(m.texture);
    if (m.kind == material_kind::ground)
        text.write("Ground");
    else if (m.kind == material_kind::water)
        text.write("Water");
    else
        text.write(static_cast<int32_t>(m.kind));
    text.write(' ', m.tiles_per_metre);
    if (m.steep)
        text.write(" s ", m.steep->material, ' ', m.steep->from_degrees, ' ', m.steep->to_degrees);
    if (m.normal_texture || m.roughness_texture || m.height_texture || m.height_blend_sharpness || m.feather ||
        m.tiling != anti_tiling::none) {
        text.write(" r ");
        text.text(m.normal_texture);
        text.text(m.roughness_texture);
        text.text(m.height_texture);
        text.write(m.height_blend_sharpness, ' ', static_cast<int32_t>(m.tiling));
        if (m.feather)
            text.write(" f ", m.feather->width_metres, ' ', m.feather->breakup);
    }
    text.write('\n');
}

void archetype_line(scheme_text& text, const catalog_archetype& a) {
    text.write("a ");
    text.text(a.id);
    text.text(a.name);
    text.text(a.mesh_ref);
    text.text(a.lod_mesh_ref);
    text.write(a.size_x, ' ', a.size_z, ' ');
    constexpr std::array names{"None", "Solid", "Wall", "WallCorner", "Diagonal"};
    auto kind = static_cast<uint32_t>(a.collision);
    if (kind < names.size())
        text.write(names[kind]);
    else
        text.write(static_cast<int32_t>(a.collision));
    text.write(' ', a.is_roof, a.interactive, ' ', a.yaw_offset_degrees, ' ', a.tags ? a.tags->size() : 0, ' ');
    if (a.tags)
        for (const auto& tag : *a.tags)
            text.text(tag);
    if (a.walk_surfaces && !a.walk_surfaces->empty()) {
        text.write("w ", a.walk_surfaces->size(), ' ');
        for (const auto& s : *a.walk_surfaces) {
            if (!s)
                text.write("- ");
            else
                text.write(s->height, ' ', s->min_x, ' ', s->max_x, ' ', s->min_z, ' ', s->max_z, ' ');
        }
    }
    if (a.collision_height)
        text.write("h ", *a.collision_height, ' ');
    if (a.collision_boxes && !a.collision_boxes->empty()) {
        text.write("b ", a.collision_boxes->size(), ' ');
        for (const auto& b : *a.collision_boxes) {
            if (!b)
                text.write("- ");
            else
                text.write(b->min_x, ' ', b->max_x, ' ', b->min_y, ' ', b->max_y, ' ', b->min_z, ' ', b->max_z, ' ',
                           b->yaw_degrees, ' ');
        }
    }
    text.write('\n');
}

void foliage_lines(scheme_text& text, const manifest_foliage& layer) {
    text.text(layer.id);
    text.write(layer.plane, ' ', layer.origin_x, ' ', layer.origin_z, ' ', layer.cell_size, ' ', layer.width, ' ',
               layer.height, ' ', layer.seed, ' ', layer.spacing, ' ', layer.scale_min, ' ', layer.scale_max, ' ',
               layer.root_offset, ' ', layer.exclude_indoors, layer.exclude_solid_objects, ' ', layer.door_clearance,
               ' ', layer.edge_fade, '\n');
    for (const auto& slot : required_row(layer.archetypes)) {
        const auto& a = required_row(slot);
        text.text(a.id);
        text.write(a.weight, '\n');
    }
    text.write("materials ");
    for (auto id : layer.allowed_underlays)
        text.write(id, ' ');
    text.write('\n', encode_base64(required_row(layer.density)), '\n');
}
} // namespace

digest256 catalog_identity(const fp::FpScope& scope, const version& snapshot) {
    const auto& rows = catalog(snapshot)->rows();
    scheme_text text(scope, "catalogs/");
    for (auto m : ordered(rows.materials, [](const auto& row) { return row.id; }))
        material_line(text, *m);
    for (auto a : ordered(rows.archetypes, [](const auto& row) { return ordinal(row.id); }))
        archetype_line(text, *a);
    return text.digest();
}

digest256 manifest_identity(const fp::FpScope& scope, const version* snapshot, tile_geometry geometry,
                            const hash_cases& hashes) {
    scheme_text world(scope, "");
    world.write(geometry.tile_size, '\n', geometry.plane_count, '\n', geometry.plane_height, '\n');
    for (const auto& [pos, hash] : hashes)
        world.region(pos.second, pos.first, hash);
    auto terrain = world.digest();
    const auto* foliage = snapshot ? part<manifest>(*snapshot, foliage_kind) : nullptr;
    if (!foliage || !foliage->foliage_layers || foliage->foliage_layers->empty())
        return terrain;
    scheme_text text(scope, "foliage/");
    text.write(digest_hex(terrain), '\n');
    for (auto slot :
         ordered(*foliage->foliage_layers, [](const auto& layer) { return ordinal(required_row(layer).id); }))
        foliage_lines(text, required_row(*slot));
    return text.digest();
}

digest256 world_identity(const fp::FpScope& scope, const version& snapshot, const hash_cases& unloaded) {
    const auto& geometry = *part<manifest>(snapshot, geometry_kind);
    auto hashes = unloaded;
    for (const auto entry : loaded_regions(snapshot)) {
        const auto hex = digest_hex(region_digest(snapshot, entry.coord()));
        hashes.emplace(std::pair(entry.key.z, entry.key.x), std::u16string(hex.begin(), hex.end()));
    }
    return manifest_identity(scope, &snapshot, {geometry.tile_size, geometry.plane_count, geometry.plane_height},
                             hashes);
}

khaoz_status manifest_hash_inputs(std::span<const khaoz_tiles_hash_case> rows, hash_cases& hashes,
                                  refusal_detail& error) {
    const auto sort_key = [](const auto& row) { return std::pair(row.key.rz, row.key.rx); };
    std::vector<khaoz_tiles_hash_case> order(rows.begin(), rows.end());
    std::stable_sort(order.begin(), order.end(),
                     [&](const auto& a, const auto& b) { return sort_key(a) < sort_key(b); });
    const auto reject = [&](const auto& row, khaoz_tiles_refusal_reason reason) {
        error.reason = reason;
        error.rx = row.key.rx;
        error.rz = row.key.rz;
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    };
    for (const auto& row : order) {
        if (!row.present)
            return reject(row, KHAOZ_TILES_REASON_MANIFEST_REGION_HASH_MISSING);
        auto [found, fresh] = hashes.try_emplace(sort_key(row));
        if (!fresh)
            return reject(row, KHAOZ_TILES_REASON_MANIFEST_REGION_DUPLICATE);
        for (auto unit : std::span(row.lower, row.count))
            found->second.push_back(static_cast<char16_t>(unit));
    }
    return KHAOZ_OK;
}

digest256 combined_identity(const fp::FpScope& scope, const version& snapshot, const hash_cases& unloaded) {
    scheme_text text(scope, "worldcat/");
    text.write(digest_hex(world_identity(scope, snapshot, unloaded)), '\n',
               digest_hex(catalog_identity(scope, snapshot)), '\n');
    return text.digest();
}

khaoz_status identity_inputs(const version& snapshot, const khaoz_tiles_read_context& context, uint32_t kind,
                             std::span<const khaoz_tiles_hash_case> cases, hash_cases& unloaded,
                             refusal_detail& error) {
    auto admitted = [&](khaoz_tiles_operation op) {
        requirement req{};
        req.context = context;
        req.operation = static_cast<uint8_t>(op);
        auto result = admit(snapshot, req);
        if (!result.reason)
            return true;
        error.admission_reason = result.reason;
        if (!result.field.empty())
            error.field.emplace(result.field);
        return false;
    };
    if (kind != KHAOZ_TILES_IDENTITY_CATALOGS && !admitted(KHAOZ_TILES_WORLD_IDENTITY))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (kind != KHAOZ_TILES_IDENTITY_WORLD && !admitted(KHAOZ_TILES_CATALOG_IDENTITY))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (kind == KHAOZ_TILES_IDENTITY_CATALOGS)
        return KHAOZ_OK;
    auto reject = [&](region_coord coord, khaoz_tiles_admission_reason reason) {
        error.admission_reason = reason;
        error.rx = coord.rx;
        error.rz = coord.rz;
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    };
    std::map<std::pair<int32_t, int32_t>, const source_hash*> sources;
    for (const auto entry : regions_of(snapshot)) {
        const auto coord = entry.coord();
        if (entry.membership == KHAOZ_TILES_RESIDENT) {
            if (!find_region(snapshot, coord))
                return reject(coord, KHAOZ_TILES_UNCOVERED_FIELD);
        } else if (entry.membership == KHAOZ_TILES_UNLOADED) {
            const auto* source = tile_part<source_hash>(snapshot, source_kind, coord);
            if (!source)
                return reject(coord, KHAOZ_TILES_INCOMPLETE_SCOPE);
            sources.emplace(std::pair(entry.key.z, entry.key.x), source);
        }
    }
    for (const auto& [key, source] : sources) {
        if (!source->text) {
            error.reason = KHAOZ_TILES_REASON_MANIFEST_REGION_HASH_MISSING;
            error.rx = key.second;
            error.rz = key.first;
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
    }
    for (const auto& row : cases) {
        const region_coord coord{row.key.rx, row.key.rz};
        auto it = sources.find({coord.rz, coord.rx});
        if (it == sources.end() || !row.present ||
            !std::ranges::equal(required_row(ordinal(it->second->text)), std::span(row.raw, row.count)))
            return reject(coord, KHAOZ_TILES_HASH_CASE_MISMATCH);
        auto& value = unloaded[it->first];
        for (auto unit : std::span(row.lower, row.count))
            value.push_back(static_cast<char16_t>(unit));
        sources.erase(it);
    }
    if (!sources.empty())
        return reject({sources.begin()->first.second, sources.begin()->first.first}, KHAOZ_TILES_HASH_CASE_MISMATCH);
    return KHAOZ_OK;
}
} // namespace khaoz::worlddata::tiles
