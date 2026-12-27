#include "khaoz/worlddata/tiles_read.hpp"
#include "tiles_region_draft.hpp"
#include "worlddata/terrain/cover.hpp"
#include "worlddata/tiles/archetypes_channel.hpp"
#include "worlddata/tiles/catalog_rows.hpp"
#include "worlddata/tiles/channel_inputs.hpp"
#include "worlddata/tiles/cover_channel.hpp"
#include "worlddata/tiles/cover_objects.hpp"
#include "worlddata/tiles/cover_settings.hpp"
#include "worlddata/tiles/cover_surface.hpp"
#include "worlddata/tiles/ground_channel.hpp"
#include "worlddata/tiles/height_channel.hpp"
#include "worlddata/tiles/interior_volumes.hpp"
#include "worlddata/tiles/manifest_rows.hpp"
#include "worlddata/tiles/materials_channel.hpp"
#include "worlddata/tiles/objects_channel.hpp"
#include "worlddata/tiles/reach_channel.hpp"
#include "worlddata/tiles/region_rows.hpp"
#include "worlddata/tiles/walk_channel.hpp"
#include "worlddata/tiles/water_channel.hpp"
#include "worlddata/tiles/world_description.hpp"

#include "common/fp_scope.hpp"
#include "khaoz/khaoz_tiles.h"
#include "khaoz/khaoz_worldstore.h"
#include "tiles_shared_region.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worlddata/store/version.hpp"

#include <algorithm>
#include <array>
#include <charconv>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <exception>
#include <filesystem>
#include <fstream>
#include <iomanip>
#include <iostream>
#include <iterator>
#include <memory>
#include <span>
#include <sstream>
#include <stdexcept>
#include <string>
#include <string_view>
#include <system_error>
#include <utility>
#include <vector>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

void require(bool holds, const std::string& what) {
    if (!holds)
        throw std::runtime_error(what);
}

template <class Number> Number number(std::string_view text) {
    Number value{};
    const auto [end, error] = std::from_chars(text.data(), text.data() + text.size(), value);
    require(error == std::errc{} && end == text.data() + text.size(), "Expected a number: " + std::string(text));
    return value;
}

/// The rows of one full patch, as the managed workload exported them.
struct exported_world {
    std::string header, catalog;
    std::vector<std::pair<region_coord, std::string>> regions;
};

exported_world read_world(const std::filesystem::path& folder) {
    const auto rows_of = [&](const std::vector<std::string>& fields) {
        std::ifstream file(folder / fields.at(1), std::ios::binary);
        std::string rows{std::istreambuf_iterator<char>(file), std::istreambuf_iterator<char>()};
        require(rows.size() == number<std::size_t>(fields.at(2)), "Unexpected size of " + fields.at(1));
        return rows;
    };
    std::ifstream index(folder / "world.tsv");
    require(index.is_open(), "No world.tsv in the folder");
    exported_world world;
    for (std::string line; std::getline(index, line);) {
        std::istringstream text(line);
        std::vector<std::string> fields;
        for (std::string field; std::getline(text, field, '\t');)
            fields.push_back(field);
        const auto& kind = fields.at(0);
        if (kind == "header")
            world.header = rows_of(fields);
        else if (kind == "catalog")
            world.catalog = rows_of(fields);
        else if (kind == "region")
            world.regions.emplace_back(
                region_coord{number<std::int32_t>(fields.at(3)), number<std::int32_t>(fields.at(4))}, rows_of(fields));
    }
    return world;
}

const std::uint8_t* bytes_of(const std::string& rows) {
    const void* data = rows.data();
    return static_cast<const std::uint8_t*>(data);
}

struct published_world {
    version_lease snapshot;
    std::uint64_t lineage, binding;
};

khaoz_tiles_patch_region row_of(const std::pair<region_coord, std::string>& stored, std::size_t ordinal) {
    const auto& [coord, rows] = stored;
    khaoz_tiles_patch_region region{};
    region.rx = coord.rx;
    region.rz = coord.rz;
    region.action = KHAOZ_TILES_UPSERT;
    region.rows = bytes_of(rows);
    region.row_bytes = static_cast<std::uint32_t>(rows.size());
    region.ordinal = static_cast<std::uint32_t>(ordinal);
    return region;
}

/// A document that takes whole worlds, as the managed side sends them after every edit, or one region alone.
class measured_document {
  public:
    measured_document() {
        const khaoz_worldstore_document_desc desc{sizeof(desc), KHAOZ_NATIVE_ABI_VERSION};
        require(khaoz_worldstore_create_document(&desc, &document_) == KHAOZ_OK, "No document");
    }
    ~measured_document() { khaoz_worldstore_destroy_document(document_); }
    measured_document(const measured_document&) = delete;
    measured_document& operator=(const measured_document&) = delete;

    [[nodiscard]] published_world publish(const exported_world& world);
    khaoz_tiles_publication_info send(const std::pair<region_coord, std::string>& stored);
    /// Every resident in one patch, under the catalog of the last one.
    khaoz_tiles_publication_info send_all(const std::string& header, std::span<const khaoz_tiles_patch_region> regions,
                                          khaoz_tiles_patch_tag tag);

  private:
    [[nodiscard]] khaoz_tiles_patch_desc next_patch(std::span<const khaoz_tiles_patch_region> regions) const;
    [[nodiscard]] khaoz_tiles_patch_desc full_patch(const std::string& header,
                                                    std::span<const khaoz_tiles_patch_region> regions) const;
    void apply(const khaoz_tiles_patch_desc& patch);

    khaoz_worldstore_token document_{};
    khaoz_tiles_publication_info last_{};
};

khaoz_tiles_patch_desc measured_document::next_patch(std::span<const khaoz_tiles_patch_region> regions) const {
    khaoz_tiles_patch_desc patch{};
    patch.byte_size = static_cast<std::uint32_t>(sizeof(patch));
    patch.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    patch.tag = KHAOZ_TILES_TRUSTED_LIVE;
    patch.lineage = last_.lineage;
    patch.expected_base = last_.generation;
    patch.prior_binding = last_.binding;
    patch.regions = regions.data();
    patch.region_count = static_cast<std::uint32_t>(regions.size());
    return patch;
}

khaoz_tiles_patch_desc measured_document::full_patch(const std::string& header,
                                                     std::span<const khaoz_tiles_patch_region> regions) const {
    auto patch = next_patch(regions);
    patch.header = bytes_of(header);
    patch.header_bytes = static_cast<std::uint32_t>(header.size());
    patch.catalog_covered = patch.all_residents = patch.has_order_cause = 1;
    patch.order_cause = KHAOZ_WORLDSTORE_EDIT;
    return patch;
}

void measured_document::apply(const khaoz_tiles_patch_desc& patch) {
    khaoz_tiles_refusal refusal{};
    require(khaoz_tiles_apply_patch(document_, &patch, &last_, &refusal) == KHAOZ_OK && refusal.present == 0,
            "A patch was refused");
}

khaoz_tiles_publication_info measured_document::send(const std::pair<region_coord, std::string>& stored) {
    const auto region = row_of(stored, 0);
    apply(next_patch({&region, 1}));
    return last_;
}

khaoz_tiles_publication_info measured_document::send_all(const std::string& header,
                                                         std::span<const khaoz_tiles_patch_region> regions,
                                                         khaoz_tiles_patch_tag tag) {
    auto patch = full_patch(header, regions);
    patch.tag = static_cast<std::uint8_t>(tag);
    apply(patch);
    return last_;
}

published_world measured_document::publish(const exported_world& world) {
    std::vector<khaoz_tiles_patch_region> regions;
    regions.reserve(world.regions.size());
    for (const auto& stored : world.regions)
        regions.push_back(row_of(stored, regions.size()));
    auto patch = full_patch(world.header, regions);
    // The catalog of these worlds never changes.
    if (last_.binding == 0) {
        patch.catalog = bytes_of(world.catalog);
        patch.catalog_bytes = static_cast<std::uint32_t>(world.catalog.size());
        patch.catalog_action = KHAOZ_TILES_UPSERT;
    }
    apply(patch);

    khaoz_worldstore_lease_info lease{};
    std::shared_ptr<const version> snapshot;
    require(khaoz_worldstore_lease_current(document_, &lease) == KHAOZ_OK &&
                acquire_leased_version(lease.lease, snapshot) == KHAOZ_OK,
            "No version");
    khaoz_worldstore_release_lease(lease.lease);
    return {version_lease(std::move(snapshot)), last_.lineage, last_.binding};
}

/// The version outlives the document that it was published through.
published_world publish(const exported_world& world) { return measured_document().publish(world); }

std::ptrdiff_t ground_cells(const product_view& view, region_coord region) {
    const auto* body = view.resident(region);
    if (!body || body->planes.empty() || !body->planes.front().underlay)
        return 0;
    return std::ranges::count_if(*body->planes.front().underlay, [](auto key) { return key != 0; });
}

/// The region that the caller names, otherwise the first one with the most ground.
region_coord chosen_region(const exported_world& world, const product_view& view,
                           const std::vector<std::string>& asked) {
    if (asked.size() == 3)
        return {number<std::int32_t>(asked[1]), number<std::int32_t>(asked[2])};
    require(!world.regions.empty(), "The world has no region");
    return std::ranges::max_element(world.regions, {},
                                    [&](const auto& region) { return ground_cells(view, region.first); })
        ->first;
}

/// One plant for each square metre of the world, with every rule on, over ground of any kind.
foliage_rows measured_layers(float tile_size) {
    constexpr float edge = 2147483648.0F;
    foliage_rows layers;
    auto& layer = layers.emplace_back().emplace();
    layer.id = std::string("measured");
    layer.origin_x = layer.origin_z = -edge * tile_size;
    layer.cell_size = edge * tile_size;
    layer.width = layer.height = 3;
    layer.density.emplace(9, std::byte{255});
    layer.spacing = layer.scale_min = layer.scale_max = 1.0F;
    layer.archetypes.emplace().emplace_back(foliage_archetype{std::string("grass"), 1.0F});
    layer.door_clearance = layer.edge_fade = 1.5F;
    return layers;
}

/// A world without foliage gets a layer.
void add_foliage(exported_world& world) {
    manifest header;
    require(decode_manifest_rows(world.header, header), "The header cannot be read");
    if (header.foliage_layers && !header.foliage_layers->empty())
        return;
    header.foliage_action = block_action::replace;
    header.foliage_layers = measured_layers(header.tile_size);
    world.header = encode_manifest_rows(header);
}

/// The same world with another density at the first sample of each layer.
exported_world with_other_density(exported_world world) {
    manifest header;
    require(decode_manifest_rows(world.header, header), "The header cannot be read");
    bool changed = false;
    if (header.foliage_layers)
        for (auto& layer : *header.foliage_layers)
            if (layer && layer->density && !layer->density->empty()) {
                layer->density->front() ^= std::byte{1};
                changed = true;
            }
    require(changed, "The world has no foliage to edit");
    world.header = encode_manifest_rows(header);
    return world;
}

/// 32 by 32 regions with 200 objects each under one layer, and one archetype so long that every region counts.
exported_world crowded_world(std::int32_t longest_side) {
    constexpr std::int32_t across = 32, objects_each = 200;
    manifest header;
    header.format_version = 1;
    header.plane_count = 1;
    header.foliage_action = block_action::replace;
    header.foliage_layers = measured_layers(1.0F);
    catalog_data rows;
    auto& soil = rows.materials.emplace_back();
    soil.key = soil.id = 9;
    soil.name = std::string("soil");
    soil.source_name = std::string("crowded");
    for (std::int32_t side = 1; side <= 40; ++side) {
        auto& archetype = rows.archetypes.emplace_back();
        archetype.key = "prop-" + std::to_string(side);
        archetype.id = archetype.key;
        archetype.source_name = std::string("crowded");
        archetype.size_x = side == 40 ? longest_side : 1 + side % 3;
        archetype.collision = side % 2 == 0 ? collision_kind::solid : collision_kind::none;
    }
    exported_world world;
    std::uint32_t state = 1;
    // A linear congruential generator, so every run measures the same world.
    const auto next = [&](std::uint32_t below) {
        state = state * 1664525U + 1013904223U;
        return static_cast<std::int32_t>((state >> 16U) % below);
    };
    for (std::int32_t rz = 0; rz < across; ++rz)
        for (std::int32_t rx = 0; rx < across; ++rx) {
            khaoz::test::region_draft body;
            body.coord = {rx, rz};
            body.planes.resize(1);
            body.planes.front().underlay.emplace(interior_fill::max_tiles, std::uint16_t{9});
            for (std::int32_t slot = 0; slot < objects_each; ++slot) {
                auto& object = body.objects.emplace_back().emplace();
                object.id = (std::int64_t{rz} * across + rx) * objects_each + slot + 1;
                object.archetype_id = "prop-" + std::to_string(1 + next(39));
                object.x = rx * region_edge + next(64);
                object.z = rz * region_edge + next(64);
            }
            world.regions.emplace_back(body.coord, encode_region_rows(khaoz::test::store_region(body)));
        }
    world.header = encode_manifest_rows(header);
    world.catalog = encode_catalog_rows(rows);
    return world;
}

/// The points of one layer that fall in the region.
std::vector<planar_point> points_of(const khaoz::fp::FpScope& scope, const cover_area& area,
                                    const manifest_foliage& layer) {
    std::vector<planar_point> points;
    const auto scan = required_row(lattice_over(scope, area, layer.spacing));
    for (auto z = scan.first_z; z <= scan.last_z; ++z)
        for (auto x = scan.first_x; x <= scan.last_x; ++x) {
            const auto candidate = terrain::make_cover_candidate(scope, {x, z, layer.seed}, layer.spacing);
            if (area.holds({candidate.world_x, candidate.world_z}))
                points.push_back({candidate.world_x, candidate.world_z});
        }
    return points;
}

/// The coordinate and the rows of one region.
auto& stored_region(auto& world, region_coord region) {
    const auto found = std::ranges::find(world.regions, region, &std::pair<region_coord, std::string>::first);
    require(found != world.regions.end(), "The world does not have this region");
    return *found;
}

/// The same world, where every tile of one region is indoors on plane 0.
exported_world with_full_room(exported_world world, region_coord region) {
    auto& rows = stored_region(world, region).second;
    region_block body;
    std::uint64_t revision = 0;
    require(decode_region_rows(rows, body, revision), "The rows of the region are broken");
    body.planes.at(0).settings.emplace(interior_fill::max_tiles, tile_setting::Indoors);
    rows = encode_region_rows(body);
    return world;
}

template <class Build> double microseconds(Build build) {
    const auto start = std::chrono::steady_clock::now();
    const auto channel = build();
    const std::chrono::duration<double, std::micro> time = std::chrono::steady_clock::now() - start;
    require(channel != nullptr, "A read failed");
    return time.count();
}

/// The second of two equal reads, and the first one in the last column, as in tile-reads.tsv.
template <class Build> void add_row(std::string_view name, Build build) {
    const double first = microseconds(build), second = microseconds(build);
    std::cout << name << "\tnative\tkernel\t1\t" << second << '\t' << second * 1000 << "\t0\t" << first << '\n';
}

/// One patch that brings a region of the world again as it is, which publishes nothing.
void measure_unchanged_region(const exported_world& world, region_coord region) {
    measured_document document;
    static_cast<void>(document.publish(world));
    const auto& stored = stored_region(world, region);
    // The first patch that covers one region alone publishes that coverage.
    const auto generation = document.send(stored).generation;
    add_row("patch of an unchanged region", [&] {
        auto info = std::make_unique<khaoz_tiles_publication_info>(document.send(stored));
        return info->generation == generation ? std::move(info) : nullptr;
    });
}

/// The time of one call, for work that a second call would find in the cache.
template <class Run> void add_once(const std::string& name, Run run) {
    const double time = microseconds(run);
    std::cout << name << "\tnative\tkernel\t1\t" << time << '\t' << time * 1000 << "\t0\t" << time << '\n';
}

/// The region with another height in one corner. The same edit again takes it back.
region_block with_one_edit(const std::string& rows) {
    region_block body;
    std::uint64_t revision = 0;
    require(decode_region_rows(rows, body, revision), "The rows of the region are broken");
    auto& heights = body.planes.at(0).heights;
    std::vector<std::int16_t> values(4096);
    if (heights)
        values.assign(heights->begin(), heights->end());
    values.at(65) = static_cast<std::int16_t>(-1 - values.at(65));
    heights.emplace(values);
    return body;
}

/// One edited region in every kind of full patch. Each patch brings the other of two versions, so each one publishes.
void measure_edits(const exported_world& world, region_coord region) {
    measured_document document;
    auto generation = document.publish(world).snapshot->generation();
    const auto& stored = stored_region(world, region);
    const std::array rows{stored, std::pair(region, encode_region_rows(with_one_edit(stored.second)))};
    khaoz::test::shared_region shared(with_one_edit(stored.second));
    const auto edited = with_one_edit(encode_region_rows(with_one_edit(stored.second)));
    const auto& heights = required_row(edited.planes.at(0).heights);
    const khaoz::test::owned_layer other_heights(std::span(heights.data(), heights.size()));
    std::array tables{shared.planes, shared.planes};
    std::span(tables[0].at(0).layers)[0] = other_heights.token;

    enum class form : std::uint8_t { all_inline, one_inline, one_shared };
    const auto add_edits = [&](std::string_view name, form kind) {
        std::array<std::vector<khaoz_tiles_patch_region>, 2> patches;
        for (std::size_t version = 0; version < patches.size(); ++version)
            for (const auto& resident : world.regions) {
                const bool changed = resident.first == region;
                auto& row =
                    patches[version].emplace_back(row_of(changed ? rows[version] : resident, patches[version].size()));
                if (!changed && kind != form::all_inline) {
                    row.action = KHAOZ_TILES_RETAIN;
                    row.rows = nullptr;
                    row.row_bytes = 0;
                } else if (changed && kind == form::one_shared) {
                    row.rows = bytes_of(shared.rows);
                    row.row_bytes = static_cast<std::uint32_t>(shared.rows.size());
                    row.planes = tables[version].data();
                    row.plane_count = static_cast<std::uint32_t>(tables[version].size());
                }
            }
        const auto tag = kind == form::one_shared ? KHAOZ_TILES_SHARED_LIVE : KHAOZ_TILES_TRUSTED_LIVE;
        std::size_t version = 0;
        const auto send = [&] {
            version ^= 1U;
            const auto next = document.send_all(world.header, patches.at(version), tag).generation;
            return std::exchange(generation, next) + 1 == next ? &generation : nullptr;
        };
        // The first shared patch finds other buffers in the base, and the later ones find their own.
        require(send() && send(), "A patch did not change its region");
        add_row(name, send);
    };
    add_edits("edit in a full patch", form::all_inline);
    add_edits("edit with the others retained", form::one_inline);
    add_edits("shared edit with the others retained", form::one_shared);
    add_row("layer of 4096 values made and released", [&] {
        khaoz_worldstore_token token{};
        void* data = nullptr;
        const bool made = khaoz_tiles_layer_create(2, 4096, heights.data(), &token, &data) == KHAOZ_OK;
        return made && khaoz_tiles_layer_release(token) == KHAOZ_OK ? &generation : nullptr;
    });
}

/// The three parts of a smooth batch, each on its own. The version has to outlive it.
class cover_parts {
  public:
    using layer_points = std::vector<std::vector<planar_point>>;

    cover_parts(const khaoz::fp::FpScope& scope, const version& snapshot)
        : scope_(scope), snapshot_(snapshot), view_(product_view_of(snapshot, product_need::catalog)),
          layers_(foliage_of(snapshot)) {}

    [[nodiscard]] std::unique_ptr<cover_objects> objects_of(region_coord region) const {
        const auto inputs = inputs_of(scope_, snapshot_, region, tile_channel::Cover);
        product_outcome outcome;
        auto objects = std::make_unique<cover_objects>(
            collect_cover_objects(scope_, view_, layers_, region, inputs.regions.searched(view_), outcome));
        return outcome.failed() ? nullptr : std::move(objects);
    }
    [[nodiscard]] std::unique_ptr<layer_points> points_in(region_coord region) const {
        const auto area = area_of(scope_, view_, region);
        auto points = std::make_unique<layer_points>();
        for (const auto& layer : layers_)
            points->push_back(points_of(scope_, area, required_row(layer)));
        return points;
    }
    [[nodiscard]] std::unique_ptr<float> sample(const cover_objects& objects, const layer_points& points) const {
        product_outcome outcome;
        auto density = std::make_unique<float>(0.0F);
        for (std::size_t i = 0; i < layers_.size(); ++i) {
            const auto& layer = required_row(layers_[i]);
            for (const auto at : points.at(i))
                *density += sample_cover(scope_, view_, {layer, objects.on(layer.plane), true}, at, outcome).density;
        }
        return outcome.failed() ? nullptr : std::move(density);
    }

  private:
    const khaoz::fp::FpScope& scope_;
    const version& snapshot_;
    product_view view_;
    const foliage_rows& layers_;
};

/// What the objects, the lattice and the samples take of one batch, then the samples with doors that no plant is near.
void measure_parts(const khaoz::fp::FpScope& scope, const published_world& world, region_coord region) {
    const cover_parts parts(scope, *world.snapshot);
    const auto objects = parts.objects_of(region);
    const auto points = parts.points_in(region);
    require(objects != nullptr, "The objects cannot be read");
    add_row("cover objects", [&] { return parts.objects_of(region); });
    add_row("cover lattice", [&] { return parts.points_in(region); });
    add_row("cover samples", [&] { return parts.sample(*objects, *points); });

    auto crowded = *objects;
    const auto area = area_of(scope, product_view_of(*world.snapshot, product_need::catalog), region);
    for (auto& plane : crowded.planes)
        for (std::int32_t door = 0; door < 10'000; ++door)
            plane.doors.push_back({area.max_x + 1000.0F + static_cast<float>(door), area.max_z});
    add_row("cover samples with 10000 far doors", [&] { return parts.sample(crowded, *points); });
}

/// One batch where every region is searched, and its object pass alone.
void measure_crowded(const khaoz::fp::FpScope& scope) {
    const auto world = publish(crowded_world(63));
    constexpr region_coord middle{16, 16};
    const cover_parts parts(scope, *world.snapshot);
    add_row("cover channel, 204800 objects in 1024 regions", [&] {
        const auto view = product_view_of(*world.snapshot, product_need::catalog);
        product_outcome outcome;
        return build_cover_channel(scope, view, world.snapshot->generation(), middle, true, outcome);
    });
    add_row("cover objects, 204800 objects in 1024 regions", [&] { return parts.objects_of(middle); });
}

/// What one edit of the foliage costs a view that shows every region: the generations that tell it, then the batches.
void measure_foliage_edit(const khaoz::fp::FpScope& scope, measured_document& document, const exported_world& world) {
    tile_product_cache cache;
    const auto of_all = " of " + std::to_string(world.regions.size()) + " regions";
    std::size_t plants = 0;
    const auto read_all = [&](const published_world& from) {
        auto products = std::make_unique<tile_region_products>();
        plants = 0;
        for (const auto& [region, rows] : world.regions) {
            region_read_refusal refusal{};
            const region_read_request request{region, 0, tile_channel::Cover, from.lineage, from.binding};
            if (read_region_products(cache, from.snapshot, request, *products, refusal) != KHAOZ_OK)
                return std::unique_ptr<tile_region_products>();
            plants += products->cover->instances.size();
        }
        return products;
    };
    require(read_all(document.publish(world)) != nullptr, "A batch cannot be read");
    const auto edited = document.publish(with_other_density(world));
    const auto stamp_all = [&] {
        auto newest = std::make_unique<std::uint64_t>(0);
        for (const auto& [region, rows] : world.regions) {
            region_read_refusal refusal{};
            region_generations stamps{};
            const region_read_request request{region, 0, tile_channel::Cover, edited.lineage, edited.binding};
            if (read_region_generations(edited.snapshot, request, stamps, refusal) != KHAOZ_OK ||
                stamps.cover != edited.snapshot->generation())
                return std::unique_ptr<std::uint64_t>();
            *newest += stamps.cover;
        }
        return newest;
    };
    add_row("cover generations" + of_all + " after a foliage edit", stamp_all);
    add_once("cover batches" + of_all + " after a foliage edit", [&] { return read_all(edited); });
    std::cerr << plants << " plants" << of_all << '\n';
    add_row("cover warm reads" + of_all, [&] { return read_all(edited); });

    const cover_parts parts(scope, *edited.snapshot);
    std::vector<std::unique_ptr<cover_objects>> objects;
    std::vector<std::unique_ptr<cover_parts::layer_points>> points;
    add_once("cover objects" + of_all, [&] {
        for (const auto& [region, rows] : world.regions)
            objects.push_back(parts.objects_of(region));
        return &objects;
    });
    add_once("cover lattice" + of_all, [&] {
        for (const auto& [region, rows] : world.regions)
            points.push_back(parts.points_in(region));
        return &points;
    });
    add_once("cover samples" + of_all, [&] {
        for (std::size_t i = 0; i < objects.size(); ++i)
            require(parts.sample(*objects.at(i), *points.at(i)) != nullptr, "A sample failed");
        return &points;
    });
}

void measure(const std::vector<std::string>& arguments) {
    auto world = read_world(arguments.at(0));
    add_foliage(world);
    measured_document document;
    const auto published = document.publish(world);
    const auto& snapshot = published.snapshot;
    const khaoz::fp::FpScope scope;
    const auto region = chosen_region(world, product_view_of(*snapshot, product_need::world), arguments);
    std::cerr << "region " << region.rx << ' ' << region.rz << ", plane 0, "
              << ground_cells(product_view_of(*snapshot, product_need::world), region) << " cells with ground\n";

    const auto channel = [&](auto build, product_need need = product_need::world) {
        return [&, build, need] {
            const auto view = product_view_of(*snapshot, need);
            product_outcome outcome;
            return build(scope, view, snapshot->generation(), region, 0, outcome);
        };
    };
    tile_product_cache cache;
    tile_region_products products;
    // Null for a read that failed.
    const auto read = [&](std::uint32_t mask) {
        region_read_refusal refusal{};
        const region_read_request request{region, 0, mask, published.lineage, published.binding};
        return read_region_products(cache, snapshot, request, products, refusal) == KHAOZ_OK ? &products : nullptr;
    };
    const auto add_channel = [&](const std::string& name, std::uint32_t mask, auto build) {
        add_row(name + " channel", build);
        require(read(mask) != nullptr, "The first read of a channel failed");
        add_row(name + " warm read", [&] { return read(mask); });
    };
    std::cout << std::fixed << std::setprecision(1);
    std::cout << "case\tside\tpart\tcalls\ttotal_us\tns_per_call\tbytes\tfirst_us\n";
    add_channel("height", tile_channel::Height, channel(build_height_channel));
    add_channel("ground", tile_channel::Ground, channel(build_ground_channel));
    add_channel("walk", tile_channel::Walk, channel(build_walk_channel, product_need::catalog));
    add_channel("reach", tile_channel::Reach, channel(build_reach_channel, product_need::catalog));
    add_channel("objects", tile_channel::Objects, channel(build_objects_channel, product_need::catalog));
    add_channel("water", tile_channel::Water, [&] {
        const auto view = product_view_of(*snapshot, product_need::catalog);
        product_outcome outcome;
        return build_water_channel(scope, view, snapshot->generation(), region, 0, outcome);
    });
    add_channel("materials", tile_channel::Materials, [&] {
        return build_materials_channel(product_view_of(*snapshot, product_need::catalog), snapshot->generation());
    });
    add_channel("archetypes", tile_channel::Archetypes, [&] {
        return build_archetypes_channel(product_view_of(*snapshot, product_need::catalog), snapshot->generation());
    });
    const auto batch = [&](bool smooth) {
        return [&, smooth] {
            const auto view = product_view_of(*snapshot, product_need::catalog);
            product_outcome outcome;
            return build_cover_channel(scope, view, snapshot->generation(), region, smooth, outcome);
        };
    };
    add_channel("cover", tile_channel::Cover, batch(true));
    std::cerr << products.cover->instances.size() << " plants in " << products.cover->layers.size() << " layers\n";
    add_channel("cover flat", tile_channel::CoverFlat, batch(false));
    measure_parts(scope, published, region);
    measure_foliage_edit(scope, document, world);
    measure_crowded(scope);
    add_row("world description", [&] {
        return build_world_description(product_view_of(*snapshot, product_need::world), snapshot->generation());
    });
    add_row("interiors", [&] {
        product_outcome outcome;
        return build_world_interiors(scope, product_view_of(*snapshot, product_need::catalog), snapshot->generation(),
                                     outcome);
    });
    std::shared_ptr<const world_interiors> interiors;
    const auto read_interiors = [&] {
        region_read_refusal refusal{};
        return read_world_interiors(cache, snapshot, {published.lineage, published.binding}, interiors, refusal) ==
                       KHAOZ_OK
                   ? interiors.get()
                   : nullptr;
    };
    require(read_interiors() != nullptr, "The first read of the interiors failed");
    std::cerr << interiors->volumes.size() << " rooms and " << interiors->roofs.size() << " roofs in "
              << world.regions.size() << " regions\n";
    add_row("interiors warm read", read_interiors);
    measure_unchanged_region(world, region);
    measure_edits(world, region);
    const auto roomy = publish(with_full_room(world, region));
    const tile_coord middle{region.rx * 64 + 32, region.rz * 64 + 32, 0};
    const auto fill = std::make_unique<interior_fill>();
    // Null for a refused fill or one that does not hold the whole room.
    add_row("fill of 4096 tiles", [&] {
        region_read_refusal refusal{};
        const auto status = fill_interior(roomy.snapshot, roomy.lineage, middle, *fill, refusal);
        return status == KHAOZ_OK && fill->tile_count == interior_fill::max_tiles ? fill.get() : nullptr;
    });
}

} // namespace

int main(int argc, char** argv) try {
    const std::vector<std::string> arguments(argv + 1, argv + argc);
    require(arguments.size() == 1 || arguments.size() == 3, "Usage: FOLDER [REGION_X REGION_Z]");
    measure(arguments);
    return EXIT_SUCCESS;
} catch (const std::exception& error) {
    std::cerr << error.what() << '\n';
    return EXIT_FAILURE;
}
