#include "khaoz/worlddata/tiles_read.hpp"
#include "worlddata/terrain/cover.hpp"
#include "worlddata/tiles/archetypes_channel.hpp"
#include "worlddata/tiles/channel_cache.hpp"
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
#include "worlddata/tiles/region_request.hpp"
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

khaoz_tiles_patch_desc empty_patch() {
    khaoz_tiles_patch_desc patch{};
    patch.byte_size = static_cast<std::uint32_t>(sizeof(patch));
    patch.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    patch.tag = KHAOZ_TILES_TRUSTED_LIVE;
    return patch;
}

khaoz_tiles_publication_info apply(khaoz_worldstore_token document, const khaoz_tiles_patch_desc& patch) {
    khaoz_tiles_publication_info info{};
    khaoz_tiles_refusal refusal{};
    require(khaoz_tiles_apply_patch(document, &patch, &info, &refusal) == KHAOZ_OK && refusal.present == 0,
            "A patch was refused");
    return info;
}

struct opened_world {
    khaoz_worldstore_token document;
    khaoz_tiles_publication_info info;
};

opened_world open_world(const exported_world& world) {
    std::vector<khaoz_tiles_patch_region> regions;
    regions.reserve(world.regions.size());
    for (const auto& stored : world.regions)
        regions.push_back(row_of(stored, regions.size()));
    auto patch = empty_patch();
    patch.header = bytes_of(world.header);
    patch.header_bytes = static_cast<std::uint32_t>(world.header.size());
    patch.catalog = bytes_of(world.catalog);
    patch.catalog_bytes = static_cast<std::uint32_t>(world.catalog.size());
    patch.catalog_covered = 1;
    patch.catalog_action = KHAOZ_TILES_UPSERT;
    patch.regions = regions.data();
    patch.region_count = static_cast<std::uint32_t>(regions.size());
    patch.all_residents = patch.has_order_cause = 1;
    patch.order_cause = KHAOZ_WORLDSTORE_EDIT;

    const khaoz_worldstore_document_desc desc{sizeof(desc), KHAOZ_NATIVE_ABI_VERSION};
    khaoz_worldstore_token document{};
    require(khaoz_worldstore_create_document(&desc, &document) == KHAOZ_OK, "No document");
    return {document, apply(document, patch)};
}

published_world publish(const exported_world& world) {
    const auto [document, info] = open_world(world);
    khaoz_worldstore_lease_info lease{};
    std::shared_ptr<const version> snapshot;
    require(khaoz_worldstore_lease_current(document, &lease) == KHAOZ_OK &&
                acquire_leased_version(lease.lease, snapshot) == KHAOZ_OK,
            "No version");
    khaoz_worldstore_release_lease(lease.lease);
    khaoz_worldstore_destroy_document(document);
    return {version_lease(std::move(snapshot)), info.lineage, info.binding};
}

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
    const auto [document, first] = open_world(world);
    const auto row = row_of(stored_region(world, region), 0);
    auto patch = empty_patch();
    patch.lineage = first.lineage;
    patch.expected_base = first.generation;
    patch.prior_binding = first.binding;
    patch.regions = &row;
    patch.region_count = 1;
    // The first patch that covers one region alone publishes that coverage.
    patch.expected_base = apply(document, patch).generation;
    add_row("patch of an unchanged region", [&, token = document] {
        auto info = std::make_unique<khaoz_tiles_publication_info>(apply(token, patch));
        return info->generation == patch.expected_base ? std::move(info) : nullptr;
    });
    khaoz_worldstore_destroy_document(document);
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
    const auto [document, first] = open_world(world);
    const auto& stored = stored_region(world, region);
    const std::array rows{stored, std::pair(region, encode_region_rows(with_one_edit(stored.second)))};
    khaoz::test::shared_region shared(with_one_edit(stored.second));
    const auto edited = with_one_edit(encode_region_rows(with_one_edit(stored.second)));
    const auto& heights = required_row(edited.planes.at(0).heights);
    const khaoz::test::owned_layer other_heights(std::span(heights.data(), heights.size()));
    std::array tables{shared.planes, shared.planes};
    std::span(tables[0].at(0).layers)[0] = other_heights.token;

    enum class form : std::uint8_t { all_inline, one_inline, one_shared };
    auto info = first;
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
        auto patch = empty_patch();
        if (kind == form::one_shared)
            patch.tag = KHAOZ_TILES_SHARED_LIVE;
        patch.lineage = info.lineage;
        patch.header = bytes_of(world.header);
        patch.header_bytes = static_cast<std::uint32_t>(world.header.size());
        patch.catalog_covered = patch.all_residents = patch.has_order_cause = 1;
        std::size_t version = 0;
        const auto send = [&, token = document] {
            version ^= 1U;
            patch.expected_base = info.generation;
            patch.prior_binding = info.binding;
            patch.regions = patches[version].data();
            patch.region_count = static_cast<std::uint32_t>(patches[version].size());
            const auto next = apply(token, patch);
            const bool published = next.generation == info.generation + 1;
            info = next;
            return published ? &info : nullptr;
        };
        // The first shared patch finds other buffers in the base, and the later ones find their own.
        require(send() && send(), "A patch did not change its region");
        add_row(name, send);
    };
    add_edits("edit in a full patch", form::all_inline);
    add_edits("edit with the others retained", form::one_inline);
    add_edits("shared edit with the others retained", form::one_shared);
    khaoz_worldstore_destroy_document(document);
    add_row("layer of 4096 values made and released", [&] {
        khaoz_worldstore_token token{};
        void* data = nullptr;
        const bool made = khaoz_tiles_layer_create(2, 4096, heights.data(), &token, &data) == KHAOZ_OK;
        return made && khaoz_tiles_layer_release(token) == KHAOZ_OK ? &info : nullptr;
    });
}

/// Both batches, the read of one that the cache holds, and what the objects, the lattice and the samples take of one.
void measure_cover(const khaoz::fp::FpScope& scope, const published_world& world, region_coord region) {
    const auto& snapshot = *world.snapshot;
    const auto view = product_view_of(snapshot, product_need::catalog);
    const auto& layers = foliage_of(snapshot);
    const auto batch = [&](bool smooth) {
        return [&, smooth] {
            product_outcome outcome;
            return build_cover_channel(scope, view, snapshot.generation(), region, smooth, outcome);
        };
    };
    add_row("cover channel", batch(true));
    add_row("cover flat channel", batch(false));
    channel_cache cache;
    require(cache.bind_lineage(snapshot), "Another document");
    const auto read = [&]() -> std::shared_ptr<const cover_channel> {
        const region_read_request request{region, 0, tile_channel::Cover, world.lineage, world.binding};
        region_read_refusal refusal{};
        std::shared_ptr<const cover_channel> found;
        if (check_cover_request(scope, world.snapshot, request, refusal) != KHAOZ_OK ||
            cache.find_or_build<cover_channel>(
                cache_key(request.mask, region), channel_generation(scope, snapshot, request, request.mask), snapshot,
                [&](const version&, std::uint64_t) { return batch(true)(); }, found) != KHAOZ_OK)
            return nullptr;
        return found;
    };
    const auto built = read();
    require(built != nullptr, "The first read of a channel failed");
    std::cerr << built->instances.size() << " plants in " << built->layers.size() << " layers\n";
    add_row("cover warm read", read);

    const auto collect = [&](const product_view& from, std::span<const region_coord> searched) {
        product_outcome outcome;
        auto objects =
            std::make_unique<cover_objects>(collect_cover_objects(scope, from, layers, region, searched, outcome));
        return outcome.failed() ? nullptr : std::move(objects);
    };
    const auto area = area_of(scope, view, region);
    const auto scan = [&] {
        auto points = std::make_unique<std::vector<std::vector<planar_point>>>();
        for (const auto& layer : layers)
            points->push_back(points_of(scope, area, required_row(layer)));
        return points;
    };
    const auto points = scan();
    const auto sample = [&](const cover_objects& objects) {
        product_outcome outcome;
        auto density = std::make_unique<float>(0.0F);
        for (std::size_t i = 0; i < layers.size(); ++i) {
            const auto& layer = required_row(layers[i]);
            for (const auto at : points->at(i))
                *density += sample_cover(scope, view, {layer, objects.on(layer.plane), true}, at, outcome).density;
        }
        return outcome.failed() ? nullptr : std::move(density);
    };
    const auto inputs = inputs_of(scope, snapshot, region, tile_channel::Cover);
    const auto searched = inputs.regions.searched(view);
    const auto objects = collect(view, searched);
    add_row("cover objects", [&] { return collect(view, searched); });
    add_row("cover lattice", scan);
    add_row("cover samples", [&] { return sample(*objects); });

    auto crowded = *objects;
    for (auto& plane : crowded.planes)
        for (std::int32_t door = 0; door < 10'000; ++door)
            plane.doors.push_back({area.max_x + 1000.0F + static_cast<float>(door), area.max_z});
    add_row("cover samples with 10000 far doors", [&] { return sample(crowded); });
}

void measure(const std::vector<std::string>& arguments) {
    auto world = read_world(arguments.at(0));
    add_foliage(world);
    const auto published = publish(world);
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
    measure_cover(scope, published, region);
    add_row("world description", [&] {
        return build_world_description(product_view_of(*snapshot, product_need::world), snapshot->generation());
    });
    add_row("interiors", [&] {
        product_outcome outcome;
        return build_world_interiors(scope, product_view_of(*snapshot, product_need::catalog), snapshot->generation(),
                                     outcome);
    });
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
