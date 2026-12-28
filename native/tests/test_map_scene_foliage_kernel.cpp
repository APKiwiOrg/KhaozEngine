#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/scene_foliage_kernel.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <fstream>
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

kernel_rows capture(std::span<const std::string_view, 8> row) {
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
    const auto demand = plan_scene_foliage(map, generation, window_scope());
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
    auto result = build_scene_foliage_kernel(window, product, plants, witness, bytes);
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_foliage_kernel>>(result));
    auto kernel = std::get<std::shared_ptr<const scene_foliage_kernel>>(std::move(result));
    CHECK(kernel->inventory_bytes() == bytes);
    CHECK(kernel->input_snapshot_id() == row[5]);
    CHECK(kernel->snapshot_id() == row[6]);
    for (const auto& chunk : window.chunks)
        CHECK(kernel->require_chunk(chunk.layer_id, chunk.key) == plant_status::complete);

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
              return std::string(mask.mask->id) + "=" + std::to_string(static_cast<unsigned>(selected->refused)) +
                     "/" + std::string(selected->seat);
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
