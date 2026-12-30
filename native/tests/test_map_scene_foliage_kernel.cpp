#include "map_ground_trace.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/plant_compact_budget.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/scene_foliage_kernel.hpp"
#include "worlddata/map/scene_plant_area.hpp"
#include "worlddata/map/scene_plant_chunk.hpp"
#include "worlddata/map/scene_plant_input.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <fstream>
#include <future>
#include <limits>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>

namespace {
using namespace map_prefab_inventory_trace;

template <typename T> T integer(std::string_view text) {
    T value{};
    REQUIRE(parse_integer(text, value));
    return value;
}

template <typename Rows, typename Text> std::string field(const Rows& rows, Text text) {
    std::string result;
    for (const auto& row : rows) {
        if (!result.empty())
            result.push_back(',');
        result.append(text(row));
    }
    return result.empty() ? "-" : result;
}

scene_scope window_scope() {
    constexpr static std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    return {{{}, {-2, -2}, {4, 4}, {}, {}, roles, {}, {.candidate_patches = 12, .record_reads = 5, .refinement = {}}},
            {-2, -4, -2, 4, 4, 4},
            scene_channels::all};
}

struct kernel_rows {
    std::shared_ptr<const scene_foliage_kernel> kernel;
    std::shared_ptr<const map_root> root;
};

kernel_rows capture(std::span<const std::string_view, 8> row, std::string_view mode = "scoped") {
    const auto parsed = read_map_root(row[7]);
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(parsed));
    const auto root = std::get<std::shared_ptr<const map_root>>(parsed);
    const auto assets = verify_assets(source(*root, row[1]));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
    const auto verified = std::get<std::shared_ptr<const verified_assets>>(assets);
    const auto folder = std::filesystem::path("fixtures/map/maps") / row[1];
    auto opened =
        row[2] == "tiled" ? open_map::from_folder((folder / "tiled").string()) : open_map::from_memory(row[7]);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    const auto scene = scene_generation::capture(map, verified);
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(scene));
    const auto generation = std::get<std::shared_ptr<const scene_generation>>(scene);
    auto scope = window_scope();
    if (mode != "scoped")
        scope.surfaces.limits = {};
    if (mode == "seat-refusal")
        scope.surfaces.limits.support_intersections = 0;
    const auto demand = plan_scene_foliage(map, generation, scope);
    REQUIRE(std::holds_alternative<scene_foliage_window>(demand));
    const auto& window = std::get<scene_foliage_window>(demand);

    const auto expanded = enumerate_effective_children(root, verified, {.root_digest = "product-trace"});
    REQUIRE(std::holds_alternative<std::shared_ptr<const effective_enumeration>>(expanded));
    const auto context = build_effective_context(std::get<std::shared_ptr<const effective_enumeration>>(expanded));
    REQUIRE(std::holds_alternative<std::shared_ptr<const effective_context>>(context));
    const auto ready =
        build_effective_product(std::get<std::shared_ptr<const effective_context>>(context),
                                {.native = {}, .limits = {}, .authored_water_present = root->water() != nullptr});
    REQUIRE(std::holds_alternative<std::shared_ptr<const effective_product>>(ready));
    const auto product = std::get<std::shared_ptr<const effective_product>>(ready);
    const auto discovery = discover_scene(map, generation, window.dependency_scope, window.limits, window.demand(),
                                          scene_merge_mode::defer);
    REQUIRE(discovery.status == scene_status::ready);
    const auto plants = std::make_shared<scene_foliage_result>(
        acquire_scene_foliage(discovery, window.limits, std::span(window.chunks)));
    REQUIRE(plants->status == scene_status::ready);
    const foliage_window_witness witness{.required = 1, .present = 1, .product_bytes = integer<std::size_t>(row[3])};
    const auto bytes = integer<std::size_t>(row[4]);
    auto result = mode == "scoped" ? build_scene_foliage_kernel(window, product, plants, witness, bytes)
                                   : build_scene_foliage_kernel(window, product, plants, witness);
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_foliage_kernel>>(result));
    auto kernel = std::get<std::shared_ptr<const scene_foliage_kernel>>(std::move(result));
    if (mode != "scoped")
        return {std::move(kernel), root};
    CHECK(kernel->inventory_bytes() == bytes);
    CHECK(kernel->input_snapshot_id() == row[5]);
    CHECK(kernel->snapshot_id() == row[6]);
    for (const auto& chunk : window.chunks)
        CHECK(kernel->require_chunk(chunk.layer_id, chunk.key) == plant_status::complete);

    if (row[2] == "paint") {
        auto bounded = window;
        bounded.limits.foliage.emplace().paint_targets = 0;
        const auto limited = build_scene_foliage_kernel(bounded, product, plants, witness, bytes);
        const auto* failure = std::get_if<scene_foliage_window_failure>(&limited);
        REQUIRE(failure != nullptr);
        CHECK(failure->status == scene_status::capacity_exceeded);
        REQUIRE(failure->detail.has_value());
        const auto detail = failure->detail.value_or(refusal(refusal_reason::prefab_state_unreadable));
        CHECK(detail.budget().view() == "MaxPaintTargets");
        CHECK(detail.limit() == 0);

        bounded = window;
        bounded.dependency_scope.surfaces.limits.refinement.emplace().pair_checks = 17;
        const auto narrow = build_scene_foliage_kernel(bounded, product, plants, witness, bytes);
        const auto* narrowed = std::get_if<std::shared_ptr<const scene_foliage_kernel>>(&narrow);
        REQUIRE(narrowed != nullptr);
        const auto read = (*narrowed)->acquire(scope.surfaces);
        const auto* prepared = std::get_if<std::shared_ptr<const scoped_acquisition>>(&read);
        REQUIRE(prepared != nullptr);
        const auto& refinement = (*prepared)->view().scope.limits.refinement;
        REQUIRE(refinement.has_value());
        CHECK(refinement.value_or(space_refinement_limits{}).pair_checks == 17);

        auto paint_scope = scope.surfaces;
        paint_scope.minimum = {-128, -128};
        paint_scope.maximum = {128, 128};
        exact_value edge{};
        bool have_edge = false;
        for (const auto& target : kernel->paint_for(paint_scope))
            for (const auto& region : target.regions)
                for (const auto& point : region.polygon) {
                    if (!have_edge || point.x > edge)
                        edge = point.x;
                    have_edge = true;
                }
        REQUIRE(have_edge);
        paint_scope.minimum.x = std::nextafter(edge.to_single(), std::numeric_limits<float>::infinity());
        CHECK(kernel->paint_for(paint_scope).empty());
    }

    const auto refused = build_scene_foliage_kernel(window, product, plants, witness, bytes - 1);
    const auto* failure = std::get_if<scene_foliage_window_failure>(&refused);
    REQUIRE(failure != nullptr);
    CHECK(failure->status == scene_status::capacity_exceeded);
    REQUIRE(failure->detail.has_value());
    const auto detail = failure->detail.value_or(refusal(refusal_reason::prefab_state_unreadable));
    CHECK(detail.budget().view() == "MaxPreparedBytes");
    CHECK(detail.actual_count() == static_cast<std::int64_t>(bytes));
    CHECK(detail.limit() == static_cast<std::int64_t>(bytes - 1));
    return {std::move(kernel), root};
}

void layer_inputs(const kernel_rows& input, std::span<const std::string_view, 9> row) {
    const auto* plants = input.root->foliage();
    REQUIRE(plants != nullptr);
    const auto found = std::ranges::find(plants->layers, row[1], &foliage::layer::id);
    REQUIRE(found != plants->layers.end());
    const auto& layer = *found;
    const auto& kernel = *input.kernel;
    const khaoz::fp::FpScope fp;
    CHECK(field(kernel.density_digests(layer.id), [](const auto* item) {
              return std::to_string(item->key.x) + "/" + std::to_string(item->key.z) + "=" + hex_text(item->sha256);
          }) == row[2]);
    CHECK(field(kernel.support_floors_for(fp, layer, {}), [](const auto& floor) { return floor.id; }) == row[3]);
    constexpr foliage_bounds bounds{-2, -2, 4, 4};
    const auto owners = kernel.placements_in(bounds);
    CHECK(field(owners.blockers, [](const auto& item) {
              return std::string(item.asset_id) + "/" + field(item.tags, [](const auto tag) { return tag; });
          }) == row[4]);
    CHECK(owners.candidates == integer<std::size_t>(row[5]));
    const auto masks = kernel.masks_in(layer, bounds);
    CHECK(field(masks.rows, [&](const auto& mask) {
              const auto& key = mask.mask->owner;
              const auto kind = foliage::child_names[static_cast<std::size_t>(key.kind)];
              plant_work work;
              const auto selected = kernel.owner_for(fp, layer, {kind, key.id}, {}, work);
              REQUIRE(selected.has_value());
              return std::string(mask.mask->id) + "=" + std::to_string(static_cast<unsigned>(selected->refused)) + "/" +
                     std::string(selected->seat);
          }) == row[6]);
    CHECK(masks.candidates == integer<std::size_t>(row[7]));
    CHECK(kernel.require_chunk(layer.id, {10'000, 10'000}) == static_cast<plant_status>(integer<std::uint8_t>(row[8])));
}

} // namespace

TEST_CASE("the foliage window supplies the managed retained product inputs" *
          doctest::test_suite("map_scene_foliage_kernel_seeds")) {
    std::ifstream trace("fixtures/map/scene-foliage-kernel.tsv");
    REQUIRE(trace.good());
    kernel_rows current;
    std::size_t count = 0;
    for (std::string line; std::getline(trace, line);) {
        if (!line.empty() && line.back() == '\r')
            line.pop_back();
        if (line.starts_with("G\t")) {
            const auto row = columns<8>(line, '\t');
            CAPTURE(row[1]);
            CAPTURE(row[2]);
            current = capture(row);
            ++count;
        } else {
            CAPTURE(line);
            REQUIRE(current.kernel != nullptr);
            if (line.starts_with("A\t")) {
                const auto row = columns<3>(line, '\t');
                auto scope = window_scope().surfaces;
                scope.limits = {};
                const auto acquired = current.kernel->acquire(scope);
                REQUIRE(std::holds_alternative<std::shared_ptr<const scoped_acquisition>>(acquired));
                const auto& view = std::get<std::shared_ptr<const scoped_acquisition>>(acquired)->view();
                CHECK(view.scope.limits.candidate_patches == integer<std::int32_t>(row[1]));
                CHECK(view.scope.limits.record_reads == integer<std::int32_t>(row[2]));
            } else if (line.starts_with("P\t")) {
                const auto row = columns<2>(line, '\t');
                const auto paint = current.kernel->paint_for(window_scope().surfaces);
                CHECK(field(paint, [](const auto& target) { return std::string(target.id) + "=" + target.digest; }) ==
                      row[1]);
            } else {
                layer_inputs(current, columns<9>(line, '\t'));
            }
        }
    }
    CHECK(count == 16);
}

namespace {

std::string column_digest(const scene_plant_batch& answer) {
    map_ground_tests::words words;
    const auto& columns = answer.columns;
    words.add(static_cast<std::uint8_t>(answer.status));
    words.add(columns.xs.size());
    words.add(columns.models.size());
    const auto text = [&](std::string_view value) {
        words.add(value.size());
        words.text(value);
    };
    for (const auto& model : columns.models)
        text(model);
    words.add(columns.supports.size());
    for (const auto& support : columns.supports)
        text(support);
    for (std::size_t i = 0; i < columns.xs.size(); ++i) {
        words.add(columns.xs[i]);
        words.add(columns.zs[i]);
        text(columns.supports[static_cast<std::size_t>(columns.support_indices[i])]);
        words.add(columns.model_indices[i]);
        words.add(columns.positions[i]);
        for (const auto& matrix_row : columns.transforms[i].rows)
            for (const auto item : matrix_row)
                words.add(item);
        words.add(columns.ranks[i]);
    }
    return words.digest();
}

std::string work_text(const plant_work& work) {
    const std::array measured{work.candidates,      work.samples,         work.prepare_scopes,  work.faces,
                              work.rule_candidates, work.mask_candidates, work.surface_queries, work.retained_bytes};
    return field(measured, [](auto count) { return std::to_string(count); });
}

std::string capacity_text(const std::optional<refusal>& detail) {
    if (!detail)
        return "-";
    CHECK(detail->reason == refusal_reason::work_capacity_exceeded);
    return std::string(detail->budget().view()) + "," + std::to_string(detail->actual_count()) + "," +
           std::to_string(detail->limit());
}

void compare_chunk(const scene_foliage_kernel& kernel, std::span<const std::string_view, 19> row) {
    scene_plant_limits limits;
    limits.chunk.candidates = integer<std::int32_t>(row[4]);
    limits.chunk.samples = integer<std::int32_t>(row[5]);
    limits.chunk.prepare_scopes = integer<std::int32_t>(row[6]);
    limits.chunk.faces = integer<std::int32_t>(row[7]);
    limits.bytes = integer<std::int64_t>(row[8]);
    limits.chunk.rule_candidates = integer<std::int32_t>(row[9]);
    limits.chunk.mask_candidates = integer<std::int32_t>(row[10]);
    const foliage::coord key{integer<std::int32_t>(row[2]), integer<std::int32_t>(row[3])};
    if (row[16] != "-")
        limits.clearance_limit = integer<std::size_t>(row[16]);
    const auto batch = generate_scene_plant_chunk(kernel, row[1], key, limits);
    CHECK(batch.clearance_units == integer<std::size_t>(row[17]));
    CHECK(capacity_text(batch.capacity) == row[18]);
    CHECK(batch.status == static_cast<plant_status>(integer<std::uint8_t>(row[11])));
    CHECK(batch.columns.xs.size() == integer<std::size_t>(row[12]));
    CHECK(column_digest(batch) == row[13]);
    CHECK(batch.digest == row[14]);
    CHECK(work_text(batch.work) == row[15]);
}

/// The digest of the same batch in a map of format 10, where the layer has a number.
void compare_scoped_batch(const scene_foliage_kernel& kernel, std::span<const std::string_view, 5> row) {
    const auto* captured = kernel.captured_layer(row[1]);
    REQUIRE(captured != nullptr);
    auto layer = *captured->description;
    layer.number = 1;
    const scene_plant_limits limits;
    const khaoz::fp::FpScope scope;
    plant_work work;
    plant_compact_budget budget(layer, limits.chunk, work, limits.bytes);
    plant_clearance_work clearance(limits.clearance_limit);
    const foliage::coord key{integer<std::int32_t>(row[2]), integer<std::int32_t>(row[3])};
    const auto batch = scan_scene_plant_chunk(scope, kernel, layer, {key, limits.chunk, {}, limits.admission}, budget,
                                              work, clearance);
    CHECK(batch.status == plant_status::complete);
    CHECK(batch.digest == row[4]);
}

void compare_area(const scene_foliage_kernel& kernel, std::span<const std::string_view, 11> row) {
    scene_plant_limits limits;
    limits.query_chunks = integer<std::int32_t>(row[2]);
    limits.chunk.query_samples = integer<std::int64_t>(row[3]);
    limits.bytes = integer<std::int64_t>(row[4]);
    limits.chunk.samples = integer<std::int32_t>(row[5]);
    const auto result = query_scene_plants(kernel, row[1], {-1, -1, 4, 2}, limits);
    CHECK(result.clearance_units == integer<std::size_t>(row[9]));
    CHECK(capacity_text(result.capacity) == row[10]);
    CHECK(result.status == static_cast<plant_status>(integer<std::uint8_t>(row[6])));
    CHECK(work_text(result.work) == row[7]);
    map_ground_tests::words words;
    const auto text = [&](std::string_view value) {
        words.add(value.size());
        words.text(value);
    };
    for (const auto& item : result.chunks) {
        words.add(item.key.x);
        words.add(item.key.z);
        text(item.batch.digest);
        text(work_text(item.batch.work));
        const auto& columns = item.batch.columns;
        words.add(columns.xs.size());
        for (std::size_t i = 0; i < columns.xs.size(); ++i) {
            words.add(columns.xs[i]);
            words.add(columns.zs[i]);
            text(columns.supports[static_cast<std::size_t>(columns.support_indices[i])]);
            text(columns.models[static_cast<std::size_t>(columns.model_indices[i])]);
            words.add(columns.positions[i]);
            for (const auto& matrix_row : columns.transforms[i].rows)
                for (const auto value : matrix_row)
                    words.add(value);
            words.add(columns.ranks[i]);
        }
    }
    CHECK(words.digest() == row[8]);
}

} // namespace

TEST_CASE("a window generates the managed foliage columns and admits the same work" *
          doctest::test_suite("map_scene_plant_chunk_seeds")) {
    std::ifstream source("fixtures/map/scene-foliage-kernel.tsv");
    std::ifstream trace("fixtures/map/scene-plant-chunks.tsv");
    REQUIRE(source.good());
    REQUIRE(trace.good());
    std::vector<std::string> captures;
    for (std::string line; std::getline(source, line);)
        if (line.starts_with("G\t"))
            captures.push_back(std::move(line));
    kernel_rows current;
    for (std::string line; std::getline(trace, line);) {
        if (!line.empty() && line.back() == '\r')
            line.pop_back();
        CAPTURE(line);
        if (line.starts_with("G\t")) {
            const auto group = columns<4>(line, '\t');
            const auto authored = std::ranges::find_if(captures, [&](const auto& item) {
                const auto row = columns<8>(item, '\t');
                return row[1] == group[1] && row[2] == group[2];
            });
            REQUIRE(authored != captures.end());
            current = capture(columns<8>(*authored, '\t'), group[3]);
            if (group[2] == "whole" && group[3] == "roomy") {
                const auto run = [&](std::string_view layer) {
                    return generate_scene_plant_chunk(*current.kernel, layer, {});
                };
                const auto bank = run("bank"), deck = run("deck");
                auto parallel_bank = std::async(std::launch::async, run, "bank");
                auto parallel_deck = std::async(std::launch::async, run, "deck");
                const auto first = parallel_bank.get(), second = parallel_deck.get();
                CHECK(first.digest == bank.digest);
                CHECK(second.digest == deck.digest);
                CHECK(first.work == bank.work);
                CHECK(second.work == deck.work);
                CHECK(column_digest(first) == column_digest(bank));
                CHECK(column_digest(second) == column_digest(deck));
            }
        } else if (line.starts_with("V\t")) {
            const auto generated = columns<3>(line, '\t');
            const std::array<std::string_view, 8> row{"G", generated[1], "generated", "0", "0", {}, {}, generated[2]};
            current = capture(row, "roomy");
        } else if (line.starts_with("B\t")) {
            REQUIRE(current.kernel != nullptr);
            compare_scoped_batch(*current.kernel, columns<5>(line, '\t'));
        } else if (line.starts_with("Q\t")) {
            REQUIRE(current.kernel != nullptr);
            compare_area(*current.kernel, columns<11>(line, '\t'));
        } else {
            REQUIRE(current.kernel != nullptr);
            compare_chunk(*current.kernel, columns<19>(line, '\t'));
        }
    }
}

TEST_CASE("swapped clearance rules change the chunk key and an unused tag preserves it" *
          doctest::test_suite("map_scene_plant_chunk_seeds")) {
    std::ifstream trace("fixtures/map/scene-plant-keys.tsv");
    REQUIRE(trace.good());
    std::array<std::string, 3> keys, plants;
    std::size_t index = 0;
    for (const auto name : {"before", "swapped", "unrelated"}) {
        std::string line;
        REQUIRE(std::getline(trace, line));
        if (!line.empty() && line.back() == '\r')
            line.pop_back();
        const auto fields = columns<5>(line, '\t');
        REQUIRE(fields[0] == name);
        const std::array<std::string_view, 8> row{"G", "shore", "generated", "0", "0", {}, {}, fields[4]};
        const auto fixture = capture(row, "roomy");
        const auto batch = generate_scene_plant_chunk(*fixture.kernel, "bank", {0, 0});
        REQUIRE(batch.status == plant_status::complete);
        CHECK(batch.columns.xs.size() == integer<std::size_t>(fields[1]));
        CHECK(batch.digest == fields[2]);
        CHECK(column_digest(batch) == fields[3]);
        keys[index] = batch.digest;
        plants[index++] = column_digest(batch);
    }
    std::string extra;
    CHECK_FALSE(std::getline(trace, extra));
    CHECK(keys[0] != keys[1]);
    CHECK(plants[0] != plants[1]);
    CHECK(keys[0] == keys[2]);
    CHECK(plants[0] == plants[2]);
}
