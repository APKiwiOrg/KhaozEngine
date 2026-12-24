#include "khaoz/worlddata/tiles_read.hpp"
#include "worlddata/tiles/archetypes_channel.hpp"
#include "worlddata/tiles/channel_inputs.hpp"
#include "worlddata/tiles/cover_objects.hpp"
#include "worlddata/tiles/cover_surface.hpp"
#include "worlddata/tiles/ground_channel.hpp"
#include "worlddata/tiles/ground_lattice.hpp"
#include "worlddata/tiles/height_channel.hpp"
#include "worlddata/tiles/interior_volumes.hpp"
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
#include "worlddata/store/document_registry.hpp"
#include "worlddata/store/version.hpp"

#include <algorithm>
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

published_world publish(const exported_world& world) {
    std::vector<khaoz_tiles_patch_region> regions;
    for (const auto& [coord, rows] : world.regions) {
        khaoz_tiles_patch_region region{};
        region.rx = coord.rx;
        region.rz = coord.rz;
        region.action = KHAOZ_TILES_UPSERT;
        region.rows = bytes_of(rows);
        region.row_bytes = static_cast<std::uint32_t>(rows.size());
        region.ordinal = static_cast<std::uint32_t>(regions.size());
        regions.push_back(region);
    }
    khaoz_tiles_patch_desc patch{};
    patch.byte_size = static_cast<std::uint32_t>(sizeof(patch));
    patch.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    patch.header = bytes_of(world.header);
    patch.header_bytes = static_cast<std::uint32_t>(world.header.size());
    patch.catalog = bytes_of(world.catalog);
    patch.catalog_bytes = static_cast<std::uint32_t>(world.catalog.size());
    patch.catalog_covered = 1;
    patch.catalog_action = KHAOZ_TILES_UPSERT;
    patch.regions = regions.data();
    patch.region_count = static_cast<std::uint32_t>(regions.size());
    patch.tag = KHAOZ_TILES_TRUSTED_LIVE;
    patch.all_residents = patch.has_order_cause = 1;
    patch.order_cause = KHAOZ_WORLDSTORE_EDIT;

    const khaoz_worldstore_document_desc desc{sizeof(desc), KHAOZ_NATIVE_ABI_VERSION};
    khaoz_worldstore_token document{};
    require(khaoz_worldstore_create_document(&desc, &document) == KHAOZ_OK, "No document");
    khaoz_tiles_publication_info info{};
    khaoz_tiles_refusal refusal{};
    require(khaoz_tiles_apply_patch(document, &patch, &info, &refusal) == KHAOZ_OK && refusal.present == 0,
            "The world was refused");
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

/// One layer with every rule on, over ground of any kind.
foliage_rows measured_layers(const tile_origin& origin) {
    foliage_rows layers;
    auto& layer = layers.emplace_back().emplace();
    const auto metres = origin.metres_per_tile;
    layer.origin_x = static_cast<float>(origin.x) * metres;
    layer.origin_z = -static_cast<float>(std::int64_t{origin.z} + 64) * metres;
    layer.cell_size = metres * 32.0F;
    layer.width = layer.height = 3;
    layer.density.emplace(9, std::byte{255});
    layer.door_clearance = layer.edge_fade = 1.5F;
    return layers;
}

/// Samples the middle of each tile of a region.
std::unique_ptr<float> sample_region(const khaoz::fp::FpScope& scope, const product_view& view,
                                     const cover_source& surface, const tile_origin& origin) {
    constexpr std::int32_t edge = 64;
    product_outcome outcome;
    auto density = std::make_unique<float>(0.0F);
    for (std::int32_t z = 0; z < edge; ++z)
        for (std::int32_t x = 0; x < edge; ++x) {
            const auto metres = origin.metres_per_tile;
            const planar_point middle{(static_cast<float>(origin.x + x) + 0.5F) * metres,
                                      -(static_cast<float>(origin.z + z) + 0.5F) * metres};
            *density += sample_cover(scope, view, surface, middle, outcome).density;
        }
    return outcome.failed() ? nullptr : std::move(density);
}

/// The same world, where every tile of one region is indoors on plane 0.
exported_world with_full_room(exported_world world, region_coord region) {
    const auto found = std::ranges::find(world.regions, region, &std::pair<region_coord, std::string>::first);
    require(found != world.regions.end(), "The world does not have this region");
    region_block body;
    std::uint64_t revision = 0;
    require(decode_region_rows(found->second, body, revision), "The rows of the region are broken");
    body.planes.at(0).settings.emplace(interior_fill::max_tiles, tile_setting::Indoors);
    found->second = encode_region_rows(body);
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

void measure(const std::vector<std::string>& arguments) {
    const auto world = read_world(arguments.at(0));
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
    const auto view = product_view_of(*snapshot, product_need::catalog);
    const auto origin = region_origin(view, region);
    const auto layers = measured_layers(origin);
    const auto ring = ring_around(region);
    const auto collected = [&] {
        product_outcome outcome;
        auto objects =
            std::make_unique<cover_objects>(collect_cover_objects(scope, view, layers, region, ring.named(), outcome));
        return outcome.failed() ? nullptr : std::move(objects);
    };
    add_row("cover objects", collected);
    const auto objects = collected();
    add_row("cover samples",
            [&] { return sample_region(scope, view, {required_row(layers.front()), objects->on(0), true}, origin); });
    add_row("world description", [&] {
        return build_world_description(product_view_of(*snapshot, product_need::world), snapshot->generation());
    });
    add_row("interiors", [&] {
        product_outcome outcome;
        return build_world_interiors(scope, product_view_of(*snapshot, product_need::catalog), snapshot->generation(),
                                     outcome);
    });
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
