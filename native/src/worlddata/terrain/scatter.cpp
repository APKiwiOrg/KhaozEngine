#include "scatter.hpp"

#include "noise.hpp"
#include "worlddata/math/portable_math.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <limits>
#include <numbers>
#include <vector>

namespace khaoz::worlddata::terrain {
namespace {

using kind_mix = std::span<const khaoz_terrain_prop_kind>;

constexpr uint32_t salt_jitter_x = 0x1a2b3c4du;
constexpr uint32_t salt_jitter_z = 0x5e6f7081u;
constexpr uint32_t salt_density = 0x2351f7a9u;
constexpr uint32_t salt_kind = 0x77c0ffeeu;
constexpr uint32_t salt_scale = 0x0badf00du;
constexpr uint32_t salt_yaw = 0x13579bdfu;
constexpr uint32_t salt_companion_count = 0x2c1b3a4du;
constexpr uint32_t salt_companion_angle = 0x6e5f7081u;
constexpr uint32_t salt_companion_radius = 0x3461f8b2u;
constexpr uint32_t salt_companion_kind = 0x51c0ffeeu;
constexpr uint32_t salt_companion_scale = 0x1adf00d5u;
constexpr uint32_t salt_companion_yaw = 0x24681357u;
constexpr float tau = 2.0f * std::numbers::pi_v<float>;

struct grid_point {
    int32_t x;
    int32_t z;
};

float hash01(const fp::FpScope& scope, grid_point key, uint32_t mixed_seed) noexcept {
    return hash2(scope, key.x, key.z, std::bit_cast<int32_t>(mixed_seed)) * 0.5f + 0.5f;
}

uint32_t pick_kind(kind_mix kinds, float unit_pick) noexcept {
    float total = 0.0f;
    for (const auto& kind : kinds)
        total += max_dotnet(0.0f, kind.weight);
    if (total <= 0.0f)
        return 0;

    const float target = unit_pick * total;
    float running = 0.0f;
    for (uint32_t i = 0; i < kinds.size(); ++i) {
        running += max_dotnet(0.0f, kinds[i].weight);
        if (target < running)
            return i;
    }
    return static_cast<uint32_t>(kinds.size() - 1);
}

template <class T> std::vector<T> copy_rows(std::span<const T> rows) {
    if (rows.empty())
        return {};
    return {rows.begin(), rows.end()};
}

struct scatter_rows {
    std::vector<khaoz_terrain_biome_rule> biomes;
    std::vector<khaoz_terrain_prop_kind> kinds;
    std::vector<khaoz_terrain_area> areas;
    std::vector<khaoz_terrain_point> points;
    std::vector<uint32_t> exclusions;
    std::vector<khaoz_terrain_scatter_override> overrides;

    explicit scatter_rows(const scatter_desc& desc)
        : biomes(copy_rows<khaoz_terrain_biome_rule>({desc.biomes, desc.biome_count})),
          kinds(copy_rows<khaoz_terrain_prop_kind>({desc.kinds, desc.kind_count})),
          areas(copy_rows<khaoz_terrain_area>({desc.areas, desc.area_count})),
          points(copy_rows<khaoz_terrain_point>({desc.points, desc.point_count})),
          exclusions(copy_rows<uint32_t>({desc.exclusions, desc.exclusion_count})),
          overrides(copy_rows<khaoz_terrain_scatter_override>({desc.overrides, desc.override_count})) {}
};

struct companion_rows {
    std::vector<placement> hosts;
    std::vector<uint32_t> host_ids;
    std::vector<khaoz_terrain_prop_kind> kinds;

    explicit companion_rows(const companion_desc& desc)
        : hosts(copy_rows<placement>({desc.hosts, desc.host_count})),
          host_ids(copy_rows<uint32_t>({desc.host_ids, desc.host_id_count})),
          kinds(copy_rows<khaoz_terrain_prop_kind>({desc.kinds, desc.kind_count})) {}
};

template <class T> bool has_rows(const T* rows, uint32_t count) noexcept { return count == 0 || rows; }

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Matches the named ABI slice fields.
bool valid_slice(uint32_t offset, uint32_t count, size_t total) noexcept {
    return offset <= total && count <= total - offset;
}

bool valid_scatter_rows(const scatter_rows& rows) noexcept {
    const auto valid_kinds = [&](const auto& row) {
        return valid_slice(row.kind_offset, row.kind_count, rows.kinds.size());
    };
    return std::ranges::all_of(rows.biomes, valid_kinds) &&
           std::ranges::all_of(rows.areas,
                               [&](const auto& area) {
                                   switch (area.kind) {
                                   case KHAOZ_TERRAIN_AREA_DISC:
                                   case KHAOZ_TERRAIN_AREA_BOX:
                                       return true;
                                   case KHAOZ_TERRAIN_AREA_POLYGON:
                                       return valid_slice(area.data.polygon.point_offset, area.data.polygon.point_count,
                                                          rows.points.size());
                                   default:
                                       return false;
                                   }
                               }) &&
           std::ranges::all_of(rows.exclusions, [&](uint32_t index) { return index < rows.areas.size(); }) &&
           std::ranges::all_of(rows.overrides,
                               [&](const auto& row) { return row.area_index < rows.areas.size() && valid_kinds(row); });
}

bool polygon_contains(std::span<const khaoz_terrain_point> points, point position) noexcept {
    if (points.size() < 3)
        return false;
    bool inside = false;
    auto previous = points.back();
    for (const auto& current : points) {
        if ((current.z > position.z) != (previous.z > position.z) &&
            position.x < (previous.x - current.x) * (position.z - current.z) / (previous.z - current.z) + current.x)
            inside = !inside;
        previous = current;
    }
    return inside;
}

bool contains(const scatter_rows& rows, uint32_t area_index, point position) noexcept {
    const auto& area = rows.areas[area_index];
    if (area.kind == KHAOZ_TERRAIN_AREA_DISC) {
        const auto& disc = area.data.disc;
        const float dx = position.x - disc.center_x;
        const float dz = position.z - disc.center_z;
        const float radius = max_dotnet(0.0f, disc.radius);
        return dx * dx + dz * dz <= radius * radius;
    }
    if (area.kind == KHAOZ_TERRAIN_AREA_BOX) {
        const auto& box = area.data.box;
        return position.x >= box.min_x && position.x <= box.max_x && position.z >= box.min_z && position.z <= box.max_z;
    }
    const auto& polygon = area.data.polygon;
    return polygon_contains(std::span{rows.points}.subspan(polygon.point_offset, polygon.point_count), position);
}

struct scatter_rule {
    float density = 0;
    kind_mix kinds;
};

scatter_rule rule_at(const scatter_rows& rows, uint8_t biome, point position) noexcept {
    const auto biome_rule = std::ranges::find(rows.biomes, biome, &khaoz_terrain_biome_rule::biome);
    if (biome_rule == rows.biomes.end() || biome_rule->kind_count == 0)
        return {};
    const kind_mix kinds(rows.kinds);
    scatter_rule result{biome_rule->density, kinds.subspan(biome_rule->kind_offset, biome_rule->kind_count)};
    const auto override_rule =
        std::ranges::find_if(rows.overrides, [&](const auto& row) { return contains(rows, row.area_index, position); });
    if (override_rule != rows.overrides.end()) {
        result.density = clamp_unit(result.density * override_rule->density_multiplier);
        if (override_rule->kind_count != 0)
            result.kinds = kinds.subspan(override_rule->kind_offset, override_rule->kind_count);
    }
    return result;
}

bool scatter_excluded(const scatter_desc& desc, const scatter_rows& rows, point position) noexcept {
    const float dx = position.x - desc.clearing_center_x;
    const float dz = position.z - desc.clearing_center_z;
    if (dx * dx + dz * dz < desc.clearing_radius * desc.clearing_radius)
        return true;
    return std::ranges::any_of(rows.exclusions, [&](uint32_t index) { return contains(rows, index, position); });
}

class placement_output {
  public:
    explicit placement_output(std::span<placement> dst) noexcept : dst_(dst) {}

    template <class Build> bool append(Build build) {
        if (size_ == std::numeric_limits<uint32_t>::max())
            return false;
        if (!dst_.empty())
            dst_[size_] = build();
        ++size_;
        return true;
    }

    uint32_t size() const noexcept { return size_; }

  private:
    std::span<placement> dst_;
    uint32_t size_ = 0;
};

template <class Scan>
khaoz_status count_then_fill(std::span<placement> dst, khaoz_worldstore_change_counts& counts, Scan scan) {
    placement_output sizing({});
    if (!scan(sizing))
        return KHAOZ_ERROR_UNSUPPORTED;
    counts.required = sizing.size();
    if (dst.size() < counts.required)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    if (counts.required != 0) {
        placement_output filling(dst.first(counts.required));
        scan(filling);
        counts.written = filling.size();
    }
    return KHAOZ_OK;
}

bool scan_scatter(const fp::FpScope& scope, const version& snapshot, const scatter_desc& desc, const scatter_rows& rows,
                  placement_output& output) {
    const float cell_size = desc.cell_size;
    if (rows.biomes.empty() || rows.kinds.empty() ||
        (std::isfinite(cell_size) && (desc.min_x >= desc.max_x || desc.min_z >= desc.max_z)))
        return true;
    const int32_t x_lo = floor_to_int(desc.min_x / cell_size);
    const int32_t x_hi = trunc_to_int(std::ceil(desc.max_x / cell_size));
    const int32_t z_lo = floor_to_int(desc.min_z / cell_size);
    const int32_t z_hi = trunc_to_int(std::ceil(desc.max_z / cell_size));
    const auto seed = static_cast<uint32_t>(desc.seed);
    const float water = sample_water_level(snapshot);
    for (int64_t gz = z_lo; gz <= z_hi; ++gz) {
        const float center_z = static_cast<float>(gz) * cell_size;
        if (center_z < desc.min_z || center_z >= desc.max_z)
            continue;
        for (int64_t gx = x_lo; gx <= x_hi; ++gx) {
            const float center_x = static_cast<float>(gx) * cell_size;
            if (center_x < desc.min_x || center_x >= desc.max_x)
                continue;

            const grid_point key{static_cast<int32_t>(gx), static_cast<int32_t>(gz)};
            const auto hash = [&](uint32_t salt) { return hash01(scope, key, seed ^ salt); };
            const point position{center_x + hash(salt_jitter_x) * 2.0f * desc.jitter - desc.jitter,
                                 center_z + hash(salt_jitter_z) * 2.0f * desc.jitter - desc.jitter};
            const auto rule = rule_at(rows, sample_biomes(scope, snapshot, position.z).dominant, position);
            if (rule.kinds.empty() || hash(salt_density) >= rule.density)
                continue;

            const float height = sample_height(scope, snapshot, position.x, position.z);
            if (height < water || (desc.has_max_height && height > desc.max_height) ||
                scatter_excluded(desc, rows, position))
                continue;

            if (!output.append([&] {
                    const auto variant = pick_kind(rule.kinds, hash(salt_kind));
                    const float scale = desc.scale_min + hash(salt_scale) * (desc.scale_max - desc.scale_min);
                    const float yaw = hash(salt_yaw) * tau;
                    return placement{rule.kinds[variant].id_index, position.x, height, position.z, scale, yaw,
                                     static_cast<int32_t>(variant)};
                }))
                return false;
        }
    }
    return true;
}

bool scan_companions(const fp::FpScope& scope, const version& snapshot, const companion_desc& desc,
                     const companion_rows& rows, placement_output& output) {
    if (rows.kinds.empty() || desc.count_max < desc.count_min)
        return true;
    const auto span = add_wrapping(desc.count_max, 1u - static_cast<uint32_t>(desc.count_min));
    const auto seed = static_cast<uint32_t>(desc.seed);
    for (const auto& host : rows.hosts) {
        if (!rows.host_ids.empty() && std::ranges::find(rows.host_ids, host.id_index) == rows.host_ids.end())
            continue;

        const grid_point key{trunc_to_int(std::nearbyint(host.x * 100.0f)),
                             trunc_to_int(std::nearbyint(host.z * 100.0f))};
        const auto hash = [&](uint32_t salt, uint32_t index) {
            return hash01(scope, key, seed ^ salt ^ (index * 0x9e3779b1u));
        };
        const auto extra = trunc_to_int(hash(salt_companion_count, 0) * static_cast<float>(span));
        const auto count = std::min(desc.count_max, add_wrapping(desc.count_min, static_cast<uint32_t>(extra)));
        for (int32_t j = 0; j < count; ++j) {
            const auto index = static_cast<uint32_t>(j);
            const float angle = hash(salt_companion_angle, index) * tau;
            const float radius =
                desc.radius_min + hash(salt_companion_radius, index) * (desc.radius_max - desc.radius_min);
            const point position{host.x + radius * math::cosf(angle), host.z + radius * math::sinf(angle)};
            const float height = sample_height(scope, snapshot, position.x, position.z);
            if (desc.has_max_height && height > desc.max_height)
                continue;

            if (!output.append([&] {
                    const auto variant = pick_kind(rows.kinds, hash(salt_companion_kind, index));
                    const float scale =
                        desc.scale_min + hash(salt_companion_scale, index) * (desc.scale_max - desc.scale_min);
                    const float yaw = hash(salt_companion_yaw, index) * tau;
                    return placement{rows.kinds[variant].id_index, position.x, height, position.z, scale, yaw,
                                     static_cast<int32_t>(variant)};
                }))
                return false;
        }
    }
    return true;
}

} // namespace

khaoz_status scatter(const fp::FpScope& scope, const version& snapshot, const scatter_desc& desc,
                     std::span<placement> dst, khaoz_worldstore_change_counts& counts) {
    if (desc.cell_size <= 0.0f || desc.has_max_height > 1 || !has_rows(desc.biomes, desc.biome_count) ||
        !has_rows(desc.kinds, desc.kind_count) || !has_rows(desc.areas, desc.area_count) ||
        !has_rows(desc.points, desc.point_count) || !has_rows(desc.exclusions, desc.exclusion_count) ||
        !has_rows(desc.overrides, desc.override_count))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const scatter_rows rows(desc);
    if (!valid_scatter_rows(rows))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return count_then_fill(dst, counts,
                           [&](placement_output& output) { return scan_scatter(scope, snapshot, desc, rows, output); });
}

khaoz_status scatter(const fp::FpScope& scope, const version& snapshot, const companion_desc& desc,
                     std::span<placement> dst, khaoz_worldstore_change_counts& counts) {
    if (desc.has_max_height > 1 || !has_rows(desc.hosts, desc.host_count) ||
        !has_rows(desc.host_ids, desc.host_id_count) || !has_rows(desc.kinds, desc.kind_count))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const companion_rows rows(desc);
    return count_then_fill(
        dst, counts, [&](placement_output& output) { return scan_companions(scope, snapshot, desc, rows, output); });
}

} // namespace khaoz::worlddata::terrain
