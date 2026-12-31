#include "gpu_test_device.hpp"
#if defined(__APPLE__)
#include "gpu_metal_fixture.hpp"
#endif
#include "khaoz/khaoz_canvas.h"
#include "khaoz/khaoz_render.h"
#include "render/frame_packet.hpp"
#include "render_assets_fixture.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <new>
#include <optional>
#include <span>
#include <vector>

namespace {

thread_local bool watch_allocations{};
thread_local bool tracking_overflow{};
thread_local std::array<void*, 32> allocations{};
thread_local std::size_t fail_size{};
enum class allocation_match_mode : std::uint8_t {
    exact,
    at_least, // Allocators may pad large requests.
};
thread_local allocation_match_mode fail_mode{allocation_match_mode::exact};
thread_local std::size_t watched_count{};
thread_local std::size_t released_count{};

struct packet_fixture {
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(packet_fixture), 3};
    std::array<khaoz_render_packet_block, 3> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(packet_fixture, view), sizeof(khaoz_render_frame_view), 1,
         sizeof(khaoz_render_frame_view), 0},
        {KHAOZ_RENDER_BLOCK_RIGID_INSTANCES, offsetof(packet_fixture, rigid), sizeof(khaoz_render_rigid_instance), 1,
         sizeof(khaoz_render_rigid_instance), 0},
        {KHAOZ_RENDER_BLOCK_DISPLAY_LINES, offsetof(packet_fixture, lines), 2 * sizeof(khaoz_render_line_vertex), 2,
         sizeof(khaoz_render_line_vertex), 0},
    }};
    khaoz_render_frame_view view{};
    khaoz_render_rigid_instance rigid{};
    std::array<khaoz_render_line_vertex, 2> lines{};
};

struct allocation_packet {
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(allocation_packet), 8};
    std::array<khaoz_render_packet_block, 8> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(allocation_packet, view), sizeof(khaoz_render_frame_view), 1,
         sizeof(khaoz_render_frame_view), 0},
        {KHAOZ_RENDER_BLOCK_POST_SETTINGS, offsetof(allocation_packet, post), sizeof(khaoz_render_post_settings), 1,
         sizeof(khaoz_render_post_settings), 0},
        {KHAOZ_RENDER_BLOCK_RIGID_INSTANCES, offsetof(allocation_packet, rigid), sizeof(khaoz_render_rigid_instance), 1,
         sizeof(khaoz_render_rigid_instance), 0},
        {KHAOZ_RENDER_BLOCK_SHADOW_SETTINGS, offsetof(allocation_packet, shadow), sizeof(khaoz_render_shadow_settings),
         1, sizeof(khaoz_render_shadow_settings), 0},
        {KHAOZ_RENDER_BLOCK_POINT_LIGHTS, offsetof(allocation_packet, light), sizeof(khaoz_render_point_light), 1,
         sizeof(khaoz_render_point_light), 0},
        {KHAOZ_RENDER_BLOCK_TRANSITION_SETTINGS, offsetof(allocation_packet, transition), sizeof(transition), 1,
         sizeof(transition), 0},
        {KHAOZ_RENDER_BLOCK_DISTORTION_SETTINGS, offsetof(allocation_packet, field), sizeof(field), 1, sizeof(field),
         0},
        {KHAOZ_RENDER_BLOCK_DISTORTION_SPRITES, offsetof(allocation_packet, sprites), sizeof(sprites), 3,
         sizeof(khaoz_render_distortion_sprite), 0},
    }};
    khaoz_render_frame_view view{};
    khaoz_render_post_settings post{};
    std::array<khaoz_render_rigid_instance, 2> rigid{};
    khaoz_render_shadow_settings shadow{};
    khaoz_render_point_light light{};
    khaoz_render_transition_settings transition{};
    khaoz_render_distortion_settings field{};
    std::array<khaoz_render_distortion_sprite, 3> sprites{};

    allocation_packet() { post.flags = KHAOZ_RENDER_POST_HDR; }
};

struct storage_renderer {
    khaoz::gpu::test::headless device;
    khaoz_renderer_token id{};

    storage_renderer() {
        const khaoz_render_renderer_desc desc{sizeof(desc),
                                              KHAOZ_RENDER_DESCRIPTOR_VERSION,
                                              device.id,
                                              KHAOZ_GPU_BACKEND_VULKAN,
                                              1,
                                              {KHAOZ_GPU_FORMAT_RGBA8_UNORM},
                                              KHAOZ_RENDER_NO_DEPTH,
                                              1,
                                              0,
                                              0};
        khaoz::gpu::test::ok(khaoz_render_renderer_create(&desc, &id, nullptr));
    }

    ~storage_renderer() {
        if (id != 0)
            khaoz_render_renderer_destroy(id, nullptr);
    }
};

constexpr uint32_t skinned_bones = 2;

// Every key names a live mesh.
khaoz::render::skinned_mesh_lookup posed_meshes() {
    return {nullptr, [](const void*, uint64_t) noexcept {
                return std::optional{khaoz::render::skinned_mesh_facts{skinned_bones, 0.0F, {}}};
            }};
}

std::vector<std::byte> copy_image(khaoz_renderer_token renderer, uint32_t kind) {
    uint32_t size{};
    REQUIRE(khaoz_render_copy_packed_image(renderer, nullptr, 0, &size, kind, nullptr) == KHAOZ_OK);
    std::vector<std::byte> bytes(size);
    REQUIRE(khaoz_render_copy_packed_image(renderer, bytes.data(), size, &size, kind, nullptr) == KHAOZ_OK);
    return bytes;
}

bool allocation_selected(std::size_t size, std::size_t selected_size, allocation_match_mode mode) {
    if (selected_size == 0)
        return false;
    switch (mode) {
    case allocation_match_mode::exact:
        return size == selected_size;
    case allocation_match_mode::at_least:
        return size >= selected_size;
    }
    return false;
}

} // namespace

void* operator new(std::size_t size) {
    if (allocation_selected(size, fail_size, fail_mode)) {
        fail_size = 0;
        fail_mode = allocation_match_mode::exact;
        throw std::bad_alloc{};
    }
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Observe native prepare allocations in this test executable.
    auto* memory = std::malloc(size == 0 ? 1 : size);
    if (memory == nullptr)
        throw std::bad_alloc{};
    if (watch_allocations) {
        ++watched_count;
        auto free_slot = std::ranges::find(allocations, nullptr);
        if (free_slot == allocations.end())
            tracking_overflow = true;
        else
            *free_slot = memory;
    }
    return memory;
}

// GCC inlines this but not operator new, and then reports the free() as mismatched.
#ifdef __GNUC__
[[gnu::noinline]]
#endif
void operator delete(void* memory) noexcept {
    if (watch_allocations && memory != nullptr)
        ++released_count;
    if (auto found = std::ranges::find(allocations, memory); found != allocations.end())
        *found = nullptr;
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Match this executable's replacement allocation.
    std::free(memory);
}

void operator delete(void* memory, std::size_t) noexcept { ::operator delete(memory); }

TEST_CASE("DestroyReleasesPreparedFrameAllocations" * doctest::test_suite("RenderFrameStorage")) {
    storage_renderer renderer;
    const packet_fixture packet;
    khaoz_render_prepare_results results{};
    watch_allocations = true;
    const auto prepared = khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &results, nullptr);
    watch_allocations = false;
    const auto allocated = std::ranges::count_if(allocations, [](auto* memory) { return memory != nullptr; });

    khaoz::gpu::test::ok(khaoz_render_renderer_destroy(renderer.id, nullptr));
    renderer.id = 0;

    CHECK(prepared == KHAOZ_OK);
    CHECK_FALSE(tracking_overflow);
    CHECK(allocated > 0);
    CHECK(std::ranges::all_of(allocations, [](auto* memory) { return memory == nullptr; }));
}

TEST_CASE("FailedPrepareLeavesTheLastSuccessfulFramePublished" * doctest::test_suite("RenderFrameStorage")) {
    allocation_packet candidate;
    candidate.view.view_projection[0] = 2.5F;
    candidate.rigid[0].transform[12] = 4.0F;
    candidate.light.position_radius[3] = 1.0F;
    candidate.field.divisor = 4;
    candidate.transition.active = 1;
    candidate.transition.style = KHAOZ_RENDER_TRANSITION_FROZEN_CROSSFADE;
    candidate.transition.cover = .2F;
    std::size_t allocation{};
    SUBCASE("distortion instances") { allocation = sizeof(candidate.sprites); }
    auto mode = allocation_match_mode::exact;
    SUBCASE("material images") {
        // Two instances of one mesh distinguish one material allocation from the run storage of the same stride.
        candidate.blocks[2].count = 2;
        candidate.blocks[2].size = sizeof(candidate.rigid);
        allocation = sizeof(khaoz::render::rigid_material_image);
    }
    SUBCASE("point records") { allocation = sizeof(khaoz::render::point_light_image); }
    SUBCASE("cluster image") {
        allocation = khaoz::render::point_light_clusters::buffer_bytes;
        mode = allocation_match_mode::at_least;
        CHECK(allocation_selected(allocation, allocation, mode));
        CHECK(allocation_selected(allocation + 64, allocation, mode));
        CHECK_FALSE(allocation_selected(allocation - 1, allocation, mode));
    }
    SUBCASE("shadow sources") {
        allocation = sizeof(khaoz::render::rigid_shadow_source);
        candidate.shadow.effective_mode = KHAOZ_RENDER_SHADOW_MAP;
    }
    storage_renderer renderer;
    auto prepare = [&](const allocation_packet& packet, khaoz_render_prepare_results& results) {
        return khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &results, nullptr);
    };
    auto fail_prepare = [&] {
        khaoz_render_prepare_results results{1, 1, 1, 1};
        fail_size = allocation;
        fail_mode = mode;
        const auto status = prepare(candidate, results);
        const bool fault_consumed = fail_size == 0;
        fail_size = 0;
        fail_mode = allocation_match_mode::exact;
        REQUIRE(fault_consumed);
        CHECK(status == KHAOZ_ERROR_OUT_OF_MEMORY);
        CHECK(results.block_count == 0);
        CHECK(results.rigid_instance_count == 0);
        CHECK(results.drawn_skinned_count == 0);
        CHECK(results.culled_skinned_count == 0);
    };

    fail_prepare();
    khaoz_render_refusal refusal{};
    uint32_t bytes{};
    CHECK(khaoz_render_copy_packed_image(renderer.id, nullptr, 0, &bytes, KHAOZ_RENDER_IMAGE_MODEL_FRAME, &refusal) ==
          KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(refusal.reason == KHAOZ_RENDER_REASON_FRAME_NOT_PREPARED);
    khaoz_render_record_results record{};
    CHECK(khaoz_render_record(renderer.id, 0, 0, 0, &record, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(refusal.reason == KHAOZ_RENDER_REASON_FRAME_NOT_PREPARED);

    allocation_packet baseline;
    baseline.header.block_count = 5;
    std::copy_n(baseline.blocks.begin() + 5, 3, baseline.blocks.begin() + 2);
    baseline.field.divisor = 2;
    baseline.transition.active = 1;
    baseline.transition.cover = .75F;
    baseline.transition.color[3] = 1.0F;
    baseline.sprites[0].strength = 3.0F;
    baseline.post.indirect_mode = KHAOZ_RENDER_INDIRECT_DIRECTIONAL;
    baseline.post.ambient_color[2] = .34F;
    baseline.view.view_projection[0] = 1.25F;
    khaoz_render_prepare_results prepared{};
    REQUIRE(prepare(baseline, prepared) == KHAOZ_OK);
    constexpr std::array kinds{KHAOZ_RENDER_IMAGE_MODEL_FRAME,          KHAOZ_RENDER_IMAGE_RIGID_INSTANCES,
                               KHAOZ_RENDER_IMAGE_RIGID_MATERIALS,      KHAOZ_RENDER_IMAGE_POINT_LIGHTS,
                               KHAOZ_RENDER_IMAGE_POINT_CLUSTERS,       KHAOZ_RENDER_IMAGE_DISTORTION_FRAME,
                               KHAOZ_RENDER_IMAGE_DISTORTION_INSTANCES, KHAOZ_RENDER_IMAGE_DISTORTION_APPLY,
                               KHAOZ_RENDER_IMAGE_TRANSITION_SOLID,     KHAOZ_RENDER_IMAGE_TRANSITION_CROSSFADE};
    std::array<std::vector<std::byte>, kinds.size()> previous;
    std::ranges::transform(kinds, previous.begin(), [&](auto kind) { return copy_image(renderer.id, kind); });
    fail_prepare();
    for (std::size_t i = 0; i < kinds.size(); ++i) {
        CAPTURE(kinds[i]);
        CHECK(std::ranges::equal(copy_image(renderer.id, kinds[i]), previous[i]));
    }

    khaoz::render::prepared_frame_storage storage;
    khaoz::render::frame_packet parsed_baseline{};
    khaoz::render::frame_packet parsed_candidate{};
    REQUIRE(khaoz::render::read_frame_packet(&baseline, sizeof(baseline), parsed_baseline, refusal));
    REQUIRE(khaoz::render::read_frame_packet(&candidate, sizeof(candidate), parsed_candidate, refusal));
    storage.prepare(parsed_baseline, KHAOZ_GPU_BACKEND_VULKAN);
    uint64_t baseline_digest{};
    uint64_t candidate_digest{};
    REQUIRE(khaoz_render_packet_digest(&baseline, sizeof(baseline), &baseline_digest, nullptr) == KHAOZ_OK);
    REQUIRE(khaoz_render_packet_digest(&candidate, sizeof(candidate), &candidate_digest, nullptr) == KHAOZ_OK);
    REQUIRE(baseline_digest != candidate_digest);
    REQUIRE(prepared.block_count != parsed_candidate.results.block_count);
    fail_size = allocation;
    fail_mode = mode;
    CHECK_THROWS_AS(storage.prepare(parsed_candidate, KHAOZ_GPU_BACKEND_VULKAN), std::bad_alloc);
    fail_size = 0;
    fail_mode = allocation_match_mode::exact;
    CHECK(std::ranges::equal(storage.current().view.view_projection, baseline.view.view_projection));
    CHECK(storage.current().results.block_count == prepared.block_count);
    CHECK(storage.current().results.rigid_instance_count == prepared.rigid_instance_count);

    REQUIRE(prepare(candidate, prepared) == KHAOZ_OK);
    REQUIRE(prepare(candidate, prepared) == KHAOZ_OK);
    watched_count = 0;
    watch_allocations = true;
    const auto warmed = prepare(candidate, prepared);
    watch_allocations = false;
    CHECK(warmed == KHAOZ_OK);
    CHECK_FALSE(tracking_overflow);
    CHECK(watched_count == 0);
    CHECK(std::ranges::all_of(allocations, [](auto* memory) { return memory == nullptr; }));
}

TEST_CASE("AFailedWaterImageLeavesTheLastOneAndAWarmFrameKeepsBoth" * doctest::test_suite("RenderFrameStorage")) {
    using namespace khaoz::render;
    prepared_frame_storage frames;
    frame_packet packet;
    constexpr std::array projection{1.0F / 16, 0.0F, 0.0F,       0.0F, 0.0F, 1.0F / 9, 0.0F,       0.0F,
                                    0.0F,      0.0F, -1.0F / 24, 0.0F, 0.0F, 0.0F,     -1.0F / 24, 1.0F};
    constexpr std::array inverse{16.0F, 0.0F, 0.0F,   0.0F, 0.0F, 9.0F, 0.0F,  0.0F,
                                 0.0F,  0.0F, -24.0F, 0.0F, 0.0F, 0.0F, -1.0F, 1.0F};
    std::ranges::copy(projection, packet.view.projection);
    std::ranges::copy(inverse, packet.point_cluster_view.inverse_raster_view_projection);
    packet.point_cluster_view.camera_forward[2] = -1.0F;
    packet.point_cluster_view.has_inverse = 1;
    khaoz_render_water_look look{};
    look.underwater_sunlight = 1;
    look.underwater_caustics = 1;
    look.caustic_strength = 1.0F;
    packet.water.light_direction[1] = -1.0F;
    packet.water_looks = std::as_bytes(std::span{&look, 1});
    std::array<khaoz_render_water_plane, 40> planes{};
    for (auto& plane : planes) {
        std::ranges::copy(std::array{1.0F, 0.5F, -1.5F}, plane.center);
        std::ranges::copy(std::array{0.25F, 0.25F}, plane.half_extents);
        plane.has_floor = 1;
    }
    const auto prepare = [&](std::size_t bodies) {
        packet.water_planes = std::as_bytes(std::span{planes}.first(bodies));
        frames.prepare(packet, KHAOZ_GPU_BACKEND_VULKAN);
    };
    const auto image = [&] {
        const auto words = frames.current().images.lighting.volumes.image();
        return std::vector<uint32_t>{words.begin(), words.end()};
    };
    // Column 8 and row 4 of the first slice hold the body.
    constexpr std::size_t cluster = 4 * 16 + 8;
    constexpr std::size_t first_number = 3456 + cluster * 32;
    prepare(2);
    const auto last = image();
    REQUIRE(last.size() == 114048 + 2 * 12);
    CHECK(last[cluster] == 2);
    CHECK(last[first_number + 1] == 1);

    fail_size = water_volume_clusters::buffer_bytes;
    fail_mode = allocation_match_mode::at_least;
    CHECK_THROWS_AS(prepare(planes.size()), std::bad_alloc);
    const bool fault_consumed = fail_size == 0;
    fail_size = 0;
    fail_mode = allocation_match_mode::exact;
    REQUIRE(fault_consumed);
    CHECK(image() == last);

    prepare(planes.size());
    prepare(planes.size());
    watched_count = 0;
    watch_allocations = true;
    prepare(planes.size());
    prepare(1);
    watch_allocations = false;
    CHECK(watched_count == 0);
    CHECK(frames.current().images.caustics.slots.size() == 1);
    CHECK(image()[cluster] == 1);
    CHECK(image()[first_number + 1] == 0);
}

TEST_CASE("AFailedFirstPrepareLeavesItsFrameForTheRetry" * doctest::test_suite("RenderFrameStorage")) {
    using namespace khaoz::render;
    prepared_frame_storage frames;
    frame_packet packet;
    packet.view.internal_width = packet.view.internal_height = 32;
    packet.quality.flags = KHAOZ_RENDER_QUALITY_MOTION;
    packet.temporal.active_at_begin = 1;
    packet.temporal.cut_distance = 1.0F;
    std::array<khaoz_render_rigid_instance, 64> rows{};
    packet.rigid = std::as_bytes(std::span{rows}.first(1));
    packet.results.rigid_instance_count = 1;
    packet.view.frame_index = 1;
    frames.prepare(packet, KHAOZ_GPU_BACKEND_VULKAN);
    frames.note_recorded();
    const auto recorded = packet;

    packet.view.frame_index = 2;
    packet.view.camera_cut = 1;
    packet.post.flags |= KHAOZ_RENDER_POST_BLOOM;
    packet.rigid = std::as_bytes(std::span{rows});
    packet.results.rigid_instance_count = static_cast<uint32_t>(rows.size());
    fail_size = sizeof(rows) / 4;
    fail_mode = allocation_match_mode::at_least;
    CHECK_THROWS_AS(frames.prepare(packet, KHAOZ_GPU_BACKEND_VULKAN), std::bad_alloc);
    const bool fault_consumed = fail_size == 0;
    fail_size = 0;
    fail_mode = allocation_match_mode::exact;
    REQUIRE(fault_consumed);
    CHECK(frames.current().view.frame_index == 1);

    frames.prepare(packet, KHAOZ_GPU_BACKEND_VULKAN);
    const auto& retried = frames.current().temporal.primary.diagnostics;
    CHECK(frames.current().temporal.first);
    CHECK(retried.history_valid == 0);
    CHECK(retried.last_reset == KHAOZ_RENDER_RESET_CUT_REQUESTED);

    packet = recorded;
    packet.view.frame_index = 3;
    packet.transition.active = 1;
    packet.transition.style = KHAOZ_RENDER_TRANSITION_FROZEN_CROSSFADE;
    packet.transition.cover = 1.0F;
    packet.transition.reset_generation = 1;
    frames.prepare(packet, KHAOZ_GPU_BACKEND_VULKAN);
    std::span<const std::byte> overlay;
    REQUIRE(frames.current().images.transition.image(KHAOZ_RENDER_IMAGE_TRANSITION_CROSSFADE, overlay));
    CHECK(overlay.empty());
    CHECK(frames.current().temporal.primary.diagnostics.history_valid == 1);
}

TEST_CASE("WarmKeyedFramesReuseMotionEntries" * doctest::test_suite("RenderFrameStorage")) {
    using namespace khaoz::render;
    prepared_frame_storage frames;
    frame_packet packet;
    packet.view.internal_width = packet.view.internal_height = 16;
    packet.quality.flags = KHAOZ_RENDER_QUALITY_MOTION;
    packet.temporal.active_at_begin = 1;
    std::array<khaoz_render_rigid_instance, 4> rows{};
    rows[0].motion_key = rows[3].motion_key = 1;
    rows[1].motion_key = 2;
    rows[2].motion_key = UINT64_C(0x100000000);
    rows[3].transform[12] = 7.0F;
    packet.rigid = std::as_bytes(std::span{rows});
    packet.results.rigid_instance_count = 4;
    const skin_scene scene{posed_meshes()};
    const std::array<khaoz_render_bone_matrix, 4> bones{};
    std::array<khaoz_render_skinned_instance, 2> skins{};
    for (auto& skin : skins) {
        skin.motion_key = 1;
        skin.bone_count = skinned_bones;
    }
    skins[1].first_bone = skinned_bones;
    packet.skins = std::as_bytes(std::span{skins});
    packet.bone_palette = std::as_bytes(std::span{bones});
    SUBCASE("without ambient occlusion") {}
    SUBCASE("with a second pack for refused ambient occlusion") {
        packet.temporal.ao_radius = packet.temporal.ao_strength = 0.5F;
        packet.ambient_occlusion.radius = packet.ambient_occlusion.strength = 0.5F;
    }
    const auto record = [&] {
        ++packet.view.frame_index;
        frames.prepare(packet, KHAOZ_GPU_BACKEND_VULKAN, {}, false, scene);
        frames.note_recorded();
    };
    record();
    record();
    record();
    rows[1].motion_key = 5;
    watched_count = released_count = 0;
    watch_allocations = true;
    record();
    watch_allocations = false;
    CHECK(watched_count == 0);
    CHECK(released_count == 0);
    const auto& image = frames.current().images.motion;
    REQUIRE(image.transforms.size() == 3);
    CHECK(image.transforms[0][12] == 7.0F);
    CHECK(image.slots[1] == -1.0F);
    CHECK(image.bones.size() == skins.size() * skinned_bones);
    CHECK(frames.current().temporal.primary.diagnostics.collisions == 2);
}

TEST_CASE("ARefusedGrowthKeepsTheSubmissionsOfTheFrameThatCanStillRecord" * doctest::test_suite("RenderFrameStorage")) {
    using namespace khaoz::render;
    prepared_frame_storage frames;
    const skin_scene scene{posed_meshes()};
    frame_packet packet;
    packet.view.internal_width = packet.view.internal_height = 16;
    packet.quality.flags = KHAOZ_RENDER_QUALITY_MOTION;
    packet.temporal.active_at_begin = 1;
    std::array<khaoz_render_rigid_instance, 1> boxes{};
    boxes[0].motion_key = 1;
    std::array<khaoz_render_skinned_instance, 6> skins{};
    const std::array<khaoz_render_bone_matrix, skins.size() * skinned_bones> bones{};
    for (uint32_t index = 0; index < skins.size(); ++index) {
        skins[index].motion_key = index + 1;
        skins[index].first_bone = index * skinned_bones;
        skins[index].bone_count = skinned_bones;
    }
    // One skin counts in the frame and not in its submissions, so the refused bones have a size of their own.
    skins.back().flags = KHAOZ_RENDER_RIGID_SKIP_MOTION_WRITE;
    const auto prepare = [&](std::size_t count) {
        packet.view.frame_index += 1;
        boxes[0].transform[12] = skins[0].transform[12] = static_cast<float>(packet.view.frame_index);
        packet.rigid = std::as_bytes(std::span{boxes});
        packet.results.rigid_instance_count = 1;
        packet.skins = std::as_bytes(std::span{skins}.first(count));
        packet.bone_palette = std::as_bytes(std::span{bones});
        frames.prepare(packet, KHAOZ_GPU_BACKEND_VULKAN, {}, false, scene);
    };
    prepare(1);
    frames.note_recorded();
    prepare(1);
    fail_size = (skins.size() - 1) * skinned_bones * sizeof(khaoz_render_bone_matrix);
    CHECK_THROWS_AS(prepare(skins.size()), std::bad_alloc);
    const bool fault_consumed = fail_size == 0;
    fail_size = 0;
    REQUIRE(fault_consumed);
    CHECK(frames.current().view.frame_index == 2);
    frames.note_recorded();
    packet.view.frame_index = 2;
    prepare(skins.size());
    const auto& motion = frames.current().images.motion;
    REQUIRE(motion.transforms.size() == 1);
    CHECK(motion.transforms[0][12] == 2.0F);
    REQUIRE(motion.skins.size() == skins.size());
    const auto& last = motion.skins.front();
    REQUIRE(last.has_value());
    if (last)
        CHECK(last->world[12] == 2.0F);
}

TEST_CASE("Equal recording mesh inputs reuse both phases' storage" * doctest::test_suite("RenderFrameStorage")) {
    using namespace khaoz::render;
    using namespace khaoz::render::test;
    khaoz::gpu::test::headless device;
    {
        const assets_fixture scene(device.id);
        register_rigid(scene.renderer, false, rigid_reflection());
        auto& assets = resolve(scene.renderer).assets;
        const auto material = assets.create_material(material_request());
        assets.create_mesh(mesh_request(material));

        khaoz_render_rigid_instance instance{};
        instance.mesh_key = first_mesh_key;
        packed_rigid_instances rigid;
        rigid.pack(std::as_bytes(std::span{&instance, 1}), {}, {});
        recording_meshes meshes;
        recording_mesh_bindings bindings;
        meshes.resolve(rigid, assets);
        bindings.resolve(meshes);

        watched_count = 0;
        watch_allocations = true;
        meshes.resolve(rigid, assets);
        bindings.resolve(meshes);
        watch_allocations = false;

        CHECK(watched_count == 0);
        REQUIRE(meshes[0] != nullptr);
        CHECK(bindings[0].id() != 0);
    }
    device.verify_and_close();
}

TEST_SUITE("CanvasAllocation") {
    TEST_CASE("Canvas creation names allocation failure and leaves the device usable") {
#if defined(__APPLE__)
        const khaoz::gpu::test::metal_fixture device;
        const khaoz_canvas_desc desc{sizeof(desc), KHAOZ_CANVAS_DESCRIPTOR_VERSION, device.owner,
                                     KHAOZ_GPU_BACKEND_METAL};
#else
        const khaoz::gpu::test::headless device;
        const khaoz_canvas_desc desc{sizeof(desc), KHAOZ_CANVAS_DESCRIPTOR_VERSION, device.id,
                                     KHAOZ_GPU_BACKEND_VULKAN};
#endif
        khaoz_canvas_token canvas{};
        REQUIRE(khaoz_canvas_create(&desc, &canvas, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_canvas_destroy(canvas, nullptr) == KHAOZ_OK);

        khaoz_canvas_refusal refusal{};
        fail_size = 1;
        fail_mode = allocation_match_mode::at_least;
        const auto status = khaoz_canvas_create(&desc, &canvas, &refusal);
        const bool failed = fail_size == 0;
        fail_size = 0;
        fail_mode = allocation_match_mode::exact;
        REQUIRE(failed);
        CHECK(status == KHAOZ_ERROR_OUT_OF_MEMORY);
        CHECK(refusal.reason == KHAOZ_CANVAS_REASON_ALLOCATION);
        CHECK(refusal.row == KHAOZ_CANVAS_NO_ROW);
        CHECK(canvas == 0);

        REQUIRE(khaoz_canvas_create(&desc, &canvas, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_canvas_destroy(canvas, nullptr) == KHAOZ_OK);
    }
}
