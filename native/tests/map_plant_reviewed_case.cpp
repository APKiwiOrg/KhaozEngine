#include "map_plant_reviewed_case.hpp"

#include "worlddata/map/patch_storage.hpp"

#include <algorithm>
#include <cstddef>
#include <memory>
#include <optional>

namespace map_plant_tests {
namespace {

namespace map = khaoz::worlddata::map;
namespace foliage = map::foliage;

const map::ground_frame frame{{{1, 1}, {1, 100}, map::row_direction::positive_z}, 0};
constexpr std::int32_t opening_slot = 5 * 64 + 5;

bool budget_scene(std::string_view scene) { return scene.ends_with("-after-budget"); }

} // namespace

/// A square patch of level cells at one metre, every one present unless the scene says otherwise.
void reviewed_case::add_patch(std::string_view id, int across, std::string_view scene, std::uint16_t underlay) {
    auto storage = std::make_unique<map::patch_storage>(*std::pmr::get_default_resource(), std::size_t{1024} * 1024);
    const auto side = static_cast<std::size_t>(across);
    const auto count = side * side;
    const auto corners = (side + 1) * (side + 1);
    const auto words = (count + 63) / 64;
    auto* heights = storage->allocate<std::int32_t>(corners);
    const bool high = id == "floor" && scene.starts_with("height-");
    std::fill_n(heights, corners, high ? 99'999'006 : 100);
    if (id == "floor" && scene == "cardinal-height-outside")
        for (std::size_t i = 0; i < corners; ++i)
            heights[i] = i % (side + 1) >= 5 ? 99'999'006 : 99'998'900;
    if (id == "floor" && scene == "centre-outside")
        std::fill_n(heights, corners, -10'000);
    auto* cells = storage->allocate<map::surface_cell>(count);
    std::fill_n(cells, count, map::surface_cell{underlay, 0, 0, 0, 0, 0});
    auto* presence = storage->allocate<std::uint64_t>(words);
    std::fill_n(presence, words, 0U);
    for (std::size_t i = 0; i < count; ++i)
        presence[i / 64] |= std::uint64_t{1} << (i % 64);
    if (scene == "patch-fault-after-budget" && id == "z-floor")
        cells[0].flags = 8;
    std::span<const map::edge_subdivision> edges;
    if ((scene == "paint-over-face-limit" && id == "paint") || (scene == "floor-face-limit" && id == "floor")) {
        auto* split = storage->allocate<map::edge_subdivision>(count * 4);
        std::size_t used = 0;
        for (int z = 0; z < across; ++z)
            for (int x = 0; x < across; ++x) {
                const auto cell = static_cast<std::size_t>(z) * side + static_cast<std::size_t>(x);
                if ((x + z) % 2 != 0) {
                    presence[cell / 64] &= ~(std::uint64_t{1} << (cell % 64));
                    continue;
                }
                for (int edge = 0; edge < 4; ++edge)
                    split[used++] = {x, z, static_cast<std::uint8_t>(edge), 64};
            }
        edges = {split, used};
    }
    storage->view = {
        {id, 0, 0}, {0, 0, across, across}, {heights, corners}, {cells, count}, {presence, words}, {}, edges, {}};
    if (id == "floor" &&
        (scene == "room-without-alias" || scene == "bound-after-budget" || scene == "bound-alias-after-budget")) {
        std::optional<map::record_ref> alias;
        if (scene != "bound-after-budget")
            alias = map::record_ref{"gone", {id, 0, 0}};
        storage->records.push_back({"room", map::space_record{map::space_kind::room, {}, alias, {}, {}, {}, {}}});
    }
    if (scene == "two-floors") {
        static constexpr map::record_ref outside{"outside", {"floor", 0, 0}};
        static constexpr std::array<std::int32_t, 1> first_cell{4 * 64 + 4}, second_cell{4 * 64 + 5};
        const bool first_floor = id == "floor";
        std::fill_n(presence, words, 0U);
        const std::size_t cell = 4 * side + (first_floor ? 4 : 5);
        presence[cell / 64] |= std::uint64_t{1} << (cell % 64);
        if (first_floor)
            storage->records.push_back(
                {"outside", map::space_record{map::space_kind::exterior, {}, {}, {}, {}, {}, {}}});
        const std::span<const std::int32_t> floor_cells = first_floor ? first_cell : second_cell;
        storage->records.push_back(
            {first_floor ? "floor-area" : "upper-area", map::space_footprint{outside,
                                                                             {id, 0, 0},
                                                                             floor_cells,
                                                                             {map::bound_kind::support_floor, id, {}},
                                                                             {map::bound_kind::open_top, {}, {}}}});
    }
    if (scene == "cell-room") {
        static constexpr map::patch_key_view room_patch{"floor", 0, 0};
        static constexpr map::record_ref outside{"outside", room_patch}, room{"room", room_patch};
        static constexpr std::array<std::int32_t, 1> room_cells{4 * 64 + 4};
        static constexpr std::array<map::lattice_address, 3> triangle{{{4, 4, 1}, {5, 4, 1}, {4, 5, 1}}};
        static constexpr std::array<map::water_ring, 1> rings{{triangle}};
        storage->records.push_back({"outside", map::space_record{map::space_kind::exterior, {}, {}, {}, {}, {}, {}}});
        storage->records.push_back({"room", map::space_record{map::space_kind::room, outside, {}, {}, {}, {}, {}}});
        storage->records.push_back({"floor-area", map::space_footprint{outside,
                                                                       room_patch,
                                                                       room_cells,
                                                                       {map::bound_kind::support_floor, "floor", {}},
                                                                       {map::bound_kind::open_top, {}, {}}}});
        storage->records.push_back(
            {"room-area",
             map::prism_domain{room, outside, "instance", "storey", {frame.lattice, {}, rings}, 0.0F, 2.0F}});
    }
    if (id == "floor" && scene.starts_with("band-"))
        storage->records.push_back({"room", map::space_record{map::space_kind::exterior, {}, {}, {}, {}, {}, {}}});
    if (id == "floor" && (scene == "opening-elsewhere" || scene == "opening-after-budget"))
        storage->records.push_back({"opening", map::horizontal_opening{{"gone", 0, 0}, {&opening_slot, 1}}});
    patches_.push_back(map::patch_storage::finish(std::move(storage)));
}

reviewed_case::reviewed_case(std::string_view scene) {
    patches_.reserve(3);
    add_patch("floor", 16, scene, 1);
    const bool sample_height = scene.starts_with("height-") || scene == "cardinal-height-outside";
    std::optional<map::space_pose> floor_pose;
    if (scene == "posed-floor")
        floor_pose = map::space_pose{0, 0.5, 0, 0.0625, 1.125};
    if (sample_height)
        floor_pose = map::space_pose{0, scene == "height-below-limit" ? 9.0 : 9.94, 0, 0, 1};
    // The ground lies below the limit, the centre of a tile at local height zero above it.
    if (scene == "centre-outside")
        floor_pose = map::space_pose{0, 1'000'050, 0, 0, 1};
    surfaces_.push_back({{"floor", frame, 0, 0, 0}, {}, floor_pose});
    if (scene == "paint-over-face-limit" || scene == "world-paint" || scene == "posed-paint") {
        add_patch("paint", scene == "paint-over-face-limit" ? 24 : 16, scene, 3);
        const auto pose = scene == "posed-paint" ? std::optional{map::space_pose{0, 0, 0, 0, 1}} : std::nullopt;
        surfaces_.push_back({{"paint", frame, 2, 0, 0}, {}, pose, "floor"});
    }
    if (scene == "opening-after-budget" || scene == "patch-fault-after-budget") {
        add_patch("second-floor", 16, scene, 1);
        surfaces_.push_back({{"second-floor", frame, 0, 0, 0}, {}, {}});
    }
    if (scene == "patch-fault-after-budget" || scene == "two-floors") {
        add_patch("z-floor", 16, scene, 1);
        surfaces_.push_back({{"z-floor", frame, 0, 0, 0}, {}, {}});
    }
    if (scene == "bound-after-budget" || scene == "bound-alias-after-budget" || scene == "posed-participant") {
        add_patch("roof", 16, scene, 1);
        const map::space_indoor_span span{"inside", {"room", {"floor", 0, 0}}, 1, 2, {}};
        const auto pose = scene == "posed-participant" ? std::optional{map::space_pose{0, 0, 0, 0, 1}} : std::nullopt;
        surfaces_.push_back({{"roof", frame, 1, 0, 0}, span, pose});
    }
    for (const auto& patch : patches_) {
        reads_.push_back({patch.data().key, map::surface_patch_status::present, &patch, {}});
        for (const auto& record : patch.data().records)
            records_.push_back({{record.id, patch.data().key}, {}});
    }
    effective.surfaces = surfaces_;
    effective.reads = reads_;
    effective.records = records_;
    effective.lists_every_surface = true;
    if (scene == "view-incomplete")
        effective.status = map::space_acquire_status::incomplete;
    if (scene == "view-capacity")
        effective.status = map::space_acquire_status::capacity_exceeded;
    if (scene == "view-not-representable")
        effective.status = map::space_acquire_status::not_representable;
    effective.has_effective_context = floor_pose.has_value() || scene == "posed-participant" || scene == "posed-paint";
    effective.scope.minimum = {0.0F, 0.0F};
    effective.scope.maximum = {64.0F, 64.0F};

    if (scene == "cell-room") {
        static constexpr std::array<map::space_storey, 1> storeys{{{"storey", "instance", 1}}};
        effective.building.storeys = storeys;
        effective.has_effective_context = true;
        layer_.exclude_indoors = true;
    }
    const float origin = 4.0F;
    full_.fill(std::byte{255});
    layer_.support = {foliage::support_kind::surface, "floor"};
    if (scene == "bound-after-budget" || scene == "bound-alias-after-budget")
        layer_.support = {foliage::support_kind::space, "room", 1.0F, 2.0F, 1.0F};
    if (scene == "two-floors")
        layer_.support = {foliage::support_kind::space, "outside", 1.0F, 2.0F, 1.0F};
    if (scene.starts_with("band-"))
        layer_.support = {foliage::support_kind::space, "room", 1e-9F, 4096.0F, 1.0F};
    layer_.origin_x = layer_.origin_z = origin;
    layer_.cell_size = 0.125F;
    layer_.width = layer_.depth = 33;
    layer_.spacing = scene == "band-no-candidates" ? 100.0F : 1.0F;
    layer_.scale_min = layer_.scale_max = 1.0F;
    layer_.models.push_back({"tuft", 1.0F});
    layer_.seed = 7;
    layer_.materials = {{1, "g", foliage::material_kind::ordinary}, {3, "g", foliage::material_kind::water}};
    layer_.sampling = {"legacy-tile", 1, 0.0F};
    layer_.exclude_solid_objects = true;
    layer_.edge_fade = (scene == "edge-of-fade" || scene == "cardinal-height-outside") ? 0.5F : 0.0F;
    for (std::int32_t z = 0; z < 2; ++z)
        for (std::int32_t x = 0; x < 2; ++x)
            layer_.chunks.push_back({{x, z}, {}, layer_.chunks.size()});
    resident_.assign(layer_.chunks.size(), scene == "band-missing-density" ? nullptr : &full_);
    foliage::rect footprint{-1.0F, -1.0F, 1.0F, 1.0F};
    if (scene == "tiny-footprint")
        footprint = {1.2246468e-16F, -1.0F, 2.0F, 1.0F};
    if (scene == "index-level")
        footprint = {-300.0F, -300.0F, 300.0F, 300.0F};
    const auto tag = scene == "tag-ignore-case" ? std::optional<std::string_view>{"caf\xc3\xa9"} : std::nullopt;
    layer_.rules.push_back({"r", "house", tag, foliage::clearance_kind::solid, footprint});
    if (scene == "rule-limit") {
        layer_.rules.push_back({"second", "house", {}, foliage::clearance_kind::solid, footprint});
        view.limits.rule_candidates = 1;
    }

    blockers_.push_back({"house", {}, {{origin + 2.0, scene == "high-pose" ? 2e6 : 0.0, origin + 2.0, 0, 1}, "floor"}});
    static constexpr std::array<std::string_view, 1> blocker_tags{"CAF\xc3\x89"};
    if (scene == "tag-ignore-case")
        blockers_.front().tags = blocker_tags;
    if (scene == "index-level" || scene == "far-mask") {
        const bool far = scene == "far-mask";
        const foliage::binding target = far ? foliage::binding{foliage::support_kind::surface, "floor"}
                                            : foliage::binding{foliage::support_kind::space, "gone", 1.0F, 2.0F, 1.0F};
        layer_.masks.push_back({"mask",
                                {foliage::reference_scope::world, foliage::child_kind::placement, far ? "q" : "p"},
                                target,
                                foliage::clearance_kind::solid,
                                {-1.0F, -1.0F, 1.0F, 1.0F}});
        mask_owners_.push_back(far ? map::plant_owner{{1000, 0, 1000, 0, 1}, {}, map::plant_status::missing_support}
                                   : blockers_.front().owner);
        view.masks_inspected = far ? 0 : 1;
        view.mask_owners = mask_owners_;
    }
    if (scene == "two-floors") {
        layer_.rules.clear();
        layer_.masks.push_back({"mask",
                                {foliage::reference_scope::world, foliage::child_kind::placement, "p"},
                                {foliage::support_kind::surface, "floor"},
                                foliage::clearance_kind::solid,
                                {-2.0F, -2.0F, 0.0F, -1.0F}});
        mask_owners_.push_back(blockers_.front().owner);
        view.masks_inspected = 1;
        view.mask_owners = mask_owners_;
    }
    view.effective = &effective;
    view.layer = &layer_;
    view.densities = resident_;
    view.declared_floors = declared_;
    view.blockers = blockers_;
    if (budget_scene(scene))
        view.limits.faces = 150;

    for (int j = 0; j < 8; ++j)
        for (int i = 0; i < 8; ++i)
            points.emplace_back(origin + 0.3F + static_cast<float>(i) * 0.45F,
                                origin + 0.3F + static_cast<float>(j) * 0.45F);
    if (scene == "edge-of-fade")
        points.emplace_back(7.0F, 6.3F);
}

} // namespace map_plant_tests
