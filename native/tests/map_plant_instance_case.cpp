#include "map_plant_instance_case.hpp"

#include "common/fp_scope.hpp"
#include "map_ground_trace.hpp"
#include "worlddata/terrain/cover.hpp"

#include <array>

namespace map_plant_tests {
namespace {

constexpr std::array<std::string_view, 4> model_names{"tuft", "fern", "reed", "moss"};
constexpr std::array<float, 6> model_weights{1.0F, 1.0F, 2.0F, 0.5F, 0.25F, 3.0F};
constexpr std::array<float, 3> scale_floors{0.5F, 0.8F, 1.0F};
constexpr std::array<float, 3> scale_spans{0.0F, 0.25F, 0.6F};
constexpr std::array<float, 4> root_offsets{0.0F, -0.01F, 0.25F, -0.5F};
constexpr std::uint32_t model_channel = 3;

} // namespace

instance_case::instance_case(int theme, int index) : cleared(theme, index) {
    map_ground_tests::random_source dice{0x696e7374ULL + static_cast<std::uint64_t>(theme % 3) * 0x100000001b3ULL,
                                         index};
    auto& layer = cleared.ground.layer();
    auto& view = cleared.ground.view;
    const auto count = 1 + dice.below(4);
    first_model_ = dice.below(4);
    layer.models.clear();
    for (std::int32_t i = 0; i < count; ++i)
        layer.models.push_back({model_names[static_cast<std::size_t>((first_model_ + i) % 4)],
                                model_weights[static_cast<std::size_t>(dice.below(6))]});
    layer.scale_min = scale_floors[static_cast<std::size_t>(dice.below(3))];
    layer.scale_max = layer.scale_min + scale_spans[static_cast<std::size_t>(dice.below(3))];
    layer.root_offset = root_offsets[static_cast<std::size_t>(dice.below(4))];
    // One sample leaves almost every candidate off the raster, so only the managed digest prepares the chunk.
    if (dice.chance(8)) {
        layer.width = 1;
        layer.depth = 1;
    }
    if (dice.chance(8))
        view.chunk = {-1, 0};
    else if (dice.chance(8))
        view.chunk = {1, 0};
    view.captured = !dice.chance(20);
    if (dice.chance(8))
        view.limits.samples = dice.below(12);
    if (dice.chance(8))
        view.limits.query_samples = dice.below(12);
    if (dice.chance(16))
        view.limits.candidates = dice.below(200);
    tied = dice.chance(3);
    // Half of the cases clear nothing and half have a full raster, or few candidates grow.
    if (dice.chance(2)) {
        layer.rules.clear();
        layer.masks.clear();
        layer.exclude_indoors = false;
        layer.exclude_solid_objects = false;
        layer.door_clearance = 0.0F;
        view.mask_owners = {};
    }
    if (dice.chance(2))
        cleared.ground.fill_raster();
}

void instance_case::tie(std::int32_t x, std::int32_t z) {
    const khaoz::fp::FpScope scope;
    auto& layer = cleared.ground.layer();
    const auto pick = khaoz::worlddata::terrain::cover_channel(scope, {x, z, layer.seed}, model_channel);
    layer.models = {{model_names[static_cast<std::size_t>(first_model_)], pick},
                    {model_names[static_cast<std::size_t>((first_model_ + 1) % 4)], 1.0F - pick}};
}

} // namespace map_plant_tests
