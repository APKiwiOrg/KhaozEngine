// The native side of the plant window timing: prepares one window on request and times its three steps.
#include "worlddata/map/asset_requests.hpp"
#include "worlddata/map/open_map.hpp"
#include "worlddata/map/plant_chunk_summary.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/scene_generation.hpp"
#include "worlddata/map/scene_plant_window.hpp"
#include "worlddata/map/typed_value.hpp"
#include "worlddata/map/verified_assets.hpp"

#include "worlddata/common/sha256.hpp"

#include <array>
#include <bit>
#include <charconv>
#include <chrono>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <deque>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <iterator>
#include <map>
#include <memory>
#include <span>
#include <string>
#include <string_view>
#include <vector>

#ifdef __linux__
#include <ctime>
#endif

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::map;
namespace fs = std::filesystem;

[[noreturn]] void fail(std::string_view what) {
    std::cerr << what << '\n';
    std::exit(1);
}

std::int64_t now() {
#ifdef __linux__
    timespec time{};
    if (clock_gettime(CLOCK_THREAD_CPUTIME_ID, &time) != 0)
        fail("thread CPU clock failed");
    return static_cast<std::int64_t>(time.tv_sec) * 1'000'000'000 + time.tv_nsec;
#else
    return std::chrono::duration_cast<std::chrono::nanoseconds>(std::chrono::steady_clock::now().time_since_epoch())
        .count();
#endif
}

std::string bytes_of(const fs::path& path) {
    std::ifstream input(path, std::ios::binary);
    if (!input)
        fail("unreadable " + path.string());
    return {std::istreambuf_iterator<char>(input), {}};
}

std::vector<std::string> split(std::string_view text, char separator) {
    std::vector<std::string> parts;
    for (std::size_t start = 0;;) {
        const auto end = text.find(separator, start);
        parts.emplace_back(text.substr(start, end - start));
        if (end == std::string_view::npos)
            return parts;
        start = end + 1;
    }
}

template <typename Number> Number number(std::string_view text) {
    Number value{};
    const auto [end, error] = std::from_chars(text.data(), text.data() + text.size(), value);
    if (error != std::errc() || end != text.data() + text.size())
        fail("not a number");
    return value;
}

std::string text_member(const json_value& row, std::string_view name) {
    const auto entry = member_named(row, name);
    if (!entry)
        fail("missing member");
    return entry->string().decoded().value_or(std::string{});
}

std::shared_ptr<const verified_assets> assets_of(const map_root& root, const fs::path& folder) {
    std::vector<asset_reference> addresses;
    if (const auto rows = root.member("nativeAssets"))
        rows->for_each_element([&](std::size_t, const json_value& row) {
            addresses.push_back({text_member(row, "id"), text_member(row, "path"), text_member(row, "sha256"), 1});
        });
    std::vector<std::optional<asset_reference_input>> roots;
    roots.reserve(addresses.size());
    for (const auto& row : addresses)
        roots.emplace_back(asset_reference_input{row.id, row.path, row.sha256, row.payload_version});
    asset_requests requests(roots);
    while (!requests.requests().empty()) {
        const auto bytes = bytes_of(folder / requests.requests().front().reference->path);
        requests.answer(std::as_bytes(std::span(bytes)));
    }
    if (!requests.graph())
        fail("asset graph refused");
    auto verified = verify_assets(requests.graph());
    if (const auto* assets = std::get_if<std::shared_ptr<const verified_assets>>(&verified))
        return *assets;
    fail("assets refused");
}

/// The values of the L line, by the names of the limits profile.
struct limit_values {
    std::map<std::string, std::int64_t, std::less<>> values;

    template <typename Number> void apply(std::string_view name, Number& value) const {
        if (const auto at = values.find(name); at != values.end())
            value = static_cast<Number>(at->second);
    }
};

struct opened_map {
    std::unique_ptr<open_map> map;
    std::shared_ptr<const scene_generation> generation;
};

struct window_input {
    const opened_map* source{};
    std::array<float, 4> edge{};
};

/// The map to open and the folder that its asset references start from.
struct map_paths {
    fs::path map;
    fs::path root;
};

opened_map open_at(const map_paths& paths, const limit_values& limits) {
    const auto& [path, root] = paths;
    auto opened = fs::is_directory(path) ? open_map::from_folder(path.string()) : open_map::from_file(path.string());
    auto* map = std::get_if<std::unique_ptr<open_map>>(&opened);
    if (map == nullptr)
        fail("map refused");
    opened_map result{std::move(*map), {}};
    const auto lease = result.map->lease();
    const auto assets = assets_of(*lease.picture().root, root);
    scene_scan_limits scan;
    limits.apply("scene.maxTiles", scan.tiles);
    limits.apply("scene.maxMetadataRows", scan.metadata_rows);
    limits.apply("scene.maxMemberships", scan.memberships);
    limits.apply("scene.maxMembershipsPerResource", scan.memberships_per_resource);
    limits.apply("scene.maxScannedBytes", scan.scanned_bytes);
    limits.apply("scene.maxMetadataBytes", scan.metadata_bytes);
    const auto captured = scene_generation::capture(*result.map, assets, scan);
    const auto* generation = std::get_if<std::shared_ptr<const scene_generation>>(&captured);
    if (generation == nullptr)
        fail("scene capture refused");
    result.generation = *generation;
    return result;
}

std::string refused(std::string_view why) { return "R\t0\t0\t0\t0\t" + std::string(why); }

/// Every column of a chunk, in the bytes that the managed side hashes.
std::string column_hash(const plant_columns& columns) {
    std::string bytes;
    const auto word = [&](std::uint32_t value) {
        for (unsigned shift = 0; shift < 32; shift += 8)
            bytes.push_back(static_cast<char>((value >> shift) & 0xFFU));
    };
    const auto integer = [&](std::int32_t value) { word(static_cast<std::uint32_t>(value)); };
    const auto single = [&](float value) { word(std::bit_cast<std::uint32_t>(value)); };
    const auto text = [&](std::string_view value) {
        integer(static_cast<std::int32_t>(value.size()));
        bytes.append(value);
    };
    integer(static_cast<std::int32_t>(columns.xs.size()));
    integer(static_cast<std::int32_t>(columns.models.size()));
    for (const auto& model : columns.models)
        text(model);
    integer(static_cast<std::int32_t>(columns.supports.size()));
    for (const auto& support : columns.supports)
        text(support);
    for (std::size_t i = 0; i < columns.xs.size(); ++i) {
        integer(columns.xs[i]);
        integer(columns.zs[i]);
        text(columns.supports.at(static_cast<std::size_t>(columns.support_indices[i])));
        integer(columns.model_indices[i]);
        single(columns.positions[i].x);
        single(columns.positions[i].y);
        single(columns.positions[i].z);
        for (const auto& row : columns.transforms[i].rows)
            for (const auto value : row)
                single(value);
        single(columns.ranks[i]);
    }
    return hex_text(khaoz::worlddata::sha256(std::as_bytes(std::span(bytes))));
}

struct made_chunk {
    std::string name;
    std::string dependency;
    std::size_t plants{};
    plant_chunk_summary_result summary;
    std::string columns;
};

std::string proof_of(const made_chunk& chunk) {
    auto text = chunk.name + ":" + chunk.dependency + ":" + chunk.columns + ":";
    if (!chunk.summary.summary)
        return text + "-;";
    const auto& summary = *chunk.summary.summary;
    text += summary.digest + ":" + std::to_string(summary.anchor.x) + "," + std::to_string(summary.anchor.y) + "," +
            std::to_string(summary.anchor.z) + ":";
    const auto& box = summary.bounds;
    std::string edges;
    for (const auto value : {box.min_x, box.min_y, box.min_z, box.max_x, box.max_y, box.max_z})
        edges += (edges.empty() ? "" : ",") + std::to_string(std::bit_cast<std::int64_t>(value));
    return text + edges + ";";
}

std::string run(const window_input& input, const limit_values& limits, std::span<const plant_model_extent> extents,
                khaoz::fp::runtime_math math) {
    constexpr static std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    const auto [x0, z0, x1, z1] = input.edge;
    float height = 64;
    limits.apply("window.height", height);
    space_query_limits query;
    limits.apply("queries.maxCandidatePatches", query.candidate_patches);
    limits.apply("queries.maxInspectedFaces", query.inspected_faces);
    limits.apply("queries.maxSupportIntersections", query.support_intersections);
    limits.apply("queries.maxPageReads", query.page_reads);
    limits.apply("queries.maxRecordReads", query.record_reads);
    limits.apply("queries.maxRecordDepth", query.record_depth);
    const scene_scope scope{
        {{}, {x0, z0}, {x1, z1}, {}, {}, roles, {}, query}, {x0, -height, z0, x1, height, z1}, scene_channels::all};
    scene_plant_window_limits window_limits;
    auto& acquisition = window_limits.scene;
    limits.apply("scene.maxPatchScopes", acquisition.patch_scopes);
    limits.apply("scene.maxPreparedFaces", acquisition.prepared_faces);
    limits.apply("scene.maxSelectedResources", acquisition.demand.selected_resources);
    limits.apply("scene.maxPreparedBytes", acquisition.demand.prepared_bytes);
    scene_foliage_limits context;
    limits.apply("foliageContext.maxSourceUtf8Bytes", context.source_bytes);
    limits.apply("foliageContext.maxChunkDescriptors", context.chunks);
    limits.apply("foliageContext.maxPlacements", context.placements);
    limits.apply("foliageContext.maxSurfacePatches", context.patches);
    limits.apply("foliageContext.maxPaintTargets", context.paint_targets);
    acquisition.demand.foliage = context;
    scene_plant_limits chunk_limits;
    limits.apply("foliage.maxCandidates", chunk_limits.chunk.candidates);
    limits.apply("foliage.maxSamples", chunk_limits.chunk.samples);
    limits.apply("foliage.maxPrepareScopes", chunk_limits.chunk.prepare_scopes);
    limits.apply("foliage.maxFaces", chunk_limits.chunk.faces);
    limits.apply("foliage.maxRuleCandidates", chunk_limits.chunk.rule_candidates);
    limits.apply("foliage.maxMaskCandidates", chunk_limits.chunk.mask_candidates);
    limits.apply("foliage.maxQuerySamples", chunk_limits.chunk.query_samples);
    limits.apply("foliage.maxQueryChunks", chunk_limits.query_chunks);
    limits.apply("foliage.maxQueryRetainedBytes", chunk_limits.bytes);

    const auto start = now();
    auto captured = scene_plant_window::capture(*input.source->map, input.source->generation, scope, window_limits);
    const auto capture_done = now();
    auto* made = std::get_if<std::unique_ptr<scene_plant_window>>(&captured);
    if (made == nullptr) {
        const auto& failure = *std::get_if<scene_plant_window_failure>(&captured);
        const auto budget = failure.capacity ? std::string(failure.capacity->budget().view()) : std::string{};
        return refused("refused:" + std::to_string(static_cast<int>(failure.status)) + ":" + budget);
    }
    auto window = std::move(*made);
    while (window->made() < window->chunks().size()) {
        const auto next = window->chunks()[window->made()];
        const auto name =
            window->layers()[next.layer] + "/" + std::to_string(next.key.x) + "/" + std::to_string(next.key.z);
        if (const auto* failure = window->generate_next(chunk_limits))
            return refused("chunk-refused:" + name + ":" + std::to_string(static_cast<int>(failure->status)));
    }
    const auto compute_done = now();

    std::vector<made_chunk> chunks;
    chunks.reserve(window->chunks().size());
    for (std::size_t i = 0; i < window->chunks().size(); ++i) {
        const auto& chunk = window->chunks()[i];
        const auto& layer = window->layers()[chunk.layer];
        const auto& rows = window->rows(i);
        auto summary = summarize_plant_chunk(rows.columns, layer, chunk.key, extents, math);
        if (summary.status != plant_status::complete)
            fail("summary refused");
        chunks.push_back({layer + "/" + std::to_string(chunk.key.x) + "/" + std::to_string(chunk.key.z),
                          rows.digest,
                          rows.columns.xs.size(),
                          std::move(summary),
                          {}});
    }
    const auto summary_done = now();
    // The full column hash is for the comparison and stands outside the times.
    for (std::size_t i = 0; i < chunks.size(); ++i)
        chunks[i].columns = column_hash(window->rows(i).columns);
    const auto release_start = now();
    window.reset();
    const auto release_done = now();

    std::size_t plants = 0;
    std::string proof;
    for (const auto& chunk : chunks) {
        plants += chunk.plants;
        proof += proof_of(chunk);
    }
    return "R\t" + std::to_string(capture_done - start) + "\t" + std::to_string(compute_done - capture_done) + "\t" +
           std::to_string(summary_done - compute_done + release_done - release_start) + "\t" + std::to_string(plants) +
           "\t" + proof;
}

int serve(int argc, char** argv) {
    if (argc != 3)
        fail("use map_window_probe DIRECTORY FUSED");
    const fs::path directory(argv[1]);
    khaoz::fp::runtime_math math{};
    math.fused_steps = std::string_view(argv[2]) == "1";

    std::deque<std::string> ids;
    std::vector<plant_model_extent> extents;
    std::vector<window_input> windows;
    std::map<std::string, opened_map> maps;
    limit_values limits;
    std::string sizes;
    for (const auto& line : split(bytes_of(directory / "windows.tsv"), '\n')) {
        if (line.empty())
            continue;
        const auto cells = split(line, '\t');
        if (cells[0] == "E") {
            const auto words = split(cells[2], ',');
            std::array<float, 8> v{};
            for (std::size_t i = 0; i < v.size(); ++i)
                v[i] = std::bit_cast<float>(number<std::int32_t>(words.at(i)));
            extents.push_back({ids.emplace_back(cells[1]), {v[0], v[1], v[2]}, {v[3], v[4], v[5]}, v[6], v[7]});
            continue;
        }
        if (cells[0] == "L") {
            for (const auto& pair : split(cells.at(1), ';')) {
                const auto parts = split(pair, '=');
                limits.values[parts.at(0)] = number<std::int64_t>(parts.at(1));
            }
            continue;
        }
        const auto map = directory / (cells.size() > 6 ? fs::path(cells[6]) : fs::path(cells[1]) / "whole.json");
        const auto root = directory / (cells.size() > 6 ? cells.at(7) : cells[1]);
        auto at = maps.find(map.string());
        if (at == maps.end())
            at = maps.emplace(map.string(), open_at({map, root}, limits)).first;
        window_input window{&at->second, {}};
        for (std::size_t i = 0; i < 4; ++i)
            window.edge[i] = std::stof(cells.at(2 + i));
        sizes += (sizes.empty() ? "" : ",") + std::to_string(at->second.generation->work().retained_bytes);
        windows.push_back(window);
    }
    const auto hash = khaoz::worlddata::detail::selected_sha256_backend();
    std::cerr << "C++ side: SHA-256 "
              << (hash == khaoz::worlddata::detail::sha256_backend::portable ? "portable" : "by instruction")
              << ", fused steps " << (math.fused_steps ? "on" : "off") << '\n';
    std::cout << "READY\t" << sizes << '\n' << std::flush;
    for (std::string command; std::getline(std::cin, command);)
        std::cout << run(windows.at(number<std::size_t>(command)), limits, extents, math) << '\n' << std::flush;
    return 0;
}

} // namespace

int main(int argc, char** argv) {
    try {
        return serve(argc, argv);
    } catch (...) {
        std::fputs("the probe failed\n", stderr);
        return 1;
    }
}
