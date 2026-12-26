#include "render/frame_packet.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <initializer_list>
#include <optional>
#include <span>
#include <vector>

namespace {

using namespace khaoz::render;

constexpr uint32_t mesh_bones = 2;
constexpr uint32_t other_bones = 3;
constexpr uint64_t gone_mesh = 9;

// The pose of a skin in one frame, by the x of its world. Its bones carry the same number.
struct submission {
    uint64_t key;
    float x;
    uint32_t bones{mesh_bones};
    uint32_t flags{};
};

struct last_pose {
    float x;
    uint32_t bones;

    bool operator==(const last_pose&) const = default;
};

using last_poses = std::vector<std::optional<last_pose>>;

struct skin_stream_rows {
    std::vector<khaoz_render_skinned_instance> rows;
    std::vector<khaoz_render_bone_matrix> bones;

    void add(const submission& skin) {
        khaoz_render_skinned_instance row{};
        row.mesh_key = skin.bones;
        row.motion_key = skin.key;
        row.transform[12] = skin.x;
        row.flags = skin.flags;
        row.first_bone = static_cast<uint32_t>(bones.size());
        row.bone_count = skin.bones;
        rows.push_back(row);
        for (uint32_t bone = 0; bone < skin.bones; ++bone)
            bones.emplace_back().matrix[0] = skin.x * 10.0F + static_cast<float>(bone);
    }

    void assign(std::initializer_list<submission> skins) {
        rows.clear();
        bones.clear();
        for (const auto& skin : skins)
            add(skin);
    }
};

struct motion_stage {
    // The key of a mesh is its bone count.
    skin_scene scene{{nullptr, [](const void*, uint64_t key) noexcept -> std::optional<skinned_mesh_facts> {
                          if (key != mesh_bones && key != other_bones)
                              return std::nullopt;
                          return skinned_mesh_facts{static_cast<uint32_t>(key), 0.0F, {}};
                      }}};
    skin_stream_rows submitted;
    skin_stream_rows missed;
    std::vector<khaoz_render_rigid_instance> rigid;
    std::vector<khaoz_render_rigid_instance> missed_rigid;
    frame_packet packet;
    prepared_frame_storage frames;

    motion_stage() {
        packet.view.internal_width = packet.view.internal_height = 16;
        packet.view.display_width = packet.view.display_height = 16;
        packet.quality.flags = KHAOZ_RENDER_QUALITY_MOTION;
        packet.temporal.active_at_begin = 1;
        packet.temporal.cut_distance = 1000.0F;
    }

    void prepare() {
        packet.skins = std::as_bytes(std::span{submitted.rows});
        packet.bone_palette = std::as_bytes(std::span{submitted.bones});
        packet.previous_skins = std::as_bytes(std::span{missed.rows});
        packet.previous_bones = std::as_bytes(std::span{missed.bones});
        packet.rigid = std::as_bytes(std::span{rigid});
        packet.previous_rigid = std::as_bytes(std::span{missed_rigid});
        packet.results.rigid_instance_count = static_cast<uint32_t>(rigid.size());
        frames.prepare(packet, KHAOZ_GPU_BACKEND_VULKAN, {}, false, scene);
    }

    void record(std::initializer_list<submission> skins) {
        ++packet.view.frame_index;
        submitted.assign(skins);
        prepare();
        frames.note_recorded();
    }

    // Checks the bones of a last pose against its world.
    [[nodiscard]] last_pose describe(const skin_pose& pose) const {
        const last_pose last{pose.world[12] + packet.view.render_origin[0], pose.bone_count};
        const auto bones = std::span{frames.current().images.motion.bones}.subspan(pose.first_bone, pose.bone_count);
        for (float bone = 0; const auto& matrix : bones)
            CHECK(matrix.matrix[0] == last.x * 10.0F + bone++);
        return last;
    }

    // What each kept skin of the prepared frame reads.
    [[nodiscard]] last_poses read() const {
        last_poses result;
        for (const auto& pose : frames.current().images.motion.skins)
            result.push_back(pose ? std::optional{describe(*pose)} : std::nullopt);
        return result;
    }

    [[nodiscard]] const khaoz_render_temporal_diagnostics& diagnostics() const {
        return frames.current().temporal.primary.diagnostics;
    }
};

khaoz_render_rigid_instance keyed_box(const submission& box) {
    khaoz_render_rigid_instance row{};
    row.motion_key = box.key;
    row.transform[12] = box.x;
    return row;
}

} // namespace

TEST_SUITE("RenderSkinMotion") {
    TEST_CASE("ASkinReadsTheLastPoseOfItsKeyMovedToThisOrigin") {
        motion_stage stage;
        constexpr uint32_t unseen = KHAOZ_RENDER_RIGID_MAIN_PASS_CULLED;
        constexpr uint32_t shadow_only = KHAOZ_RENDER_RIGID_SHADOW_ONLY | KHAOZ_RENDER_RIGID_CASTS_SHADOWS;
        constexpr uint32_t late = KHAOZ_RENDER_RIGID_SKIP_MOTION_WRITE;
        stage.record({{1, 1.0F},
                      {2, 2.0F, other_bones},
                      {3, 3.0F},
                      {4, 4.0F, mesh_bones, unseen},
                      {3, 5.0F},
                      {5, 6.0F, mesh_bones, shadow_only},
                      {6, 7.0F, mesh_bones, late},
                      {0, 8.0F}});
        CHECK(stage.read() == last_poses(6));
        CHECK(stage.diagnostics().keyed_skinned == 5);
        CHECK(stage.diagnostics().collisions == 1);

        stage.packet.view.render_origin[0] = 128.0F;
        stage.record({{0, 0.0F},
                      {2, 0.0F, other_bones},
                      {1, 0.0F},
                      {3, 0.0F},
                      {4, 0.0F},
                      {5, 0.0F},
                      {6, 0.0F},
                      {7, 0.0F},
                      {1, 0.0F, mesh_bones, late},
                      {1, 0.0F, other_bones},
                      {2, 0.0F}});
        const auto& moved = stage.frames.current().images.motion.skins.at(2);
        REQUIRE(moved.has_value());
        if (moved)
            CHECK(moved->world[12] == -127.0F);
        CHECK(stage.read() == last_poses{std::nullopt, last_pose{2.0F, other_bones}, last_pose{1.0F, mesh_bones},
                                         last_pose{5.0F, mesh_bones}, last_pose{4.0F, mesh_bones}, std::nullopt,
                                         std::nullopt, std::nullopt, last_pose{1.0F, mesh_bones}, std::nullopt,
                                         std::nullopt});
    }

    TEST_CASE("AKeyOfARigidDrawAndASkinNamesTwoPoses") {
        motion_stage stage;
        stage.rigid = {keyed_box({1, 3.0F})};
        stage.record({{1, 5.0F}});
        CHECK(stage.diagnostics().keyed_rigid == 1);
        CHECK(stage.diagnostics().keyed_skinned == 1);
        CHECK(stage.diagnostics().collisions == 0);
        stage.record({{1, 6.0F}});
        CHECK(stage.read() == last_poses{last_pose{5.0F, mesh_bones}});
        CHECK(stage.frames.current().images.motion.transforms.at(0)[12] == 3.0F);
    }

    // A skin leaves the frame it is drawn in with x equal to the frame index.
    TEST_CASE("AFrameReadsTheSubmissionsOfTheBeginBefore") {
        motion_stage stage;
        const auto draw = [&] { stage.record({{1, static_cast<float>(stage.packet.view.frame_index + 1)}}); };
        const auto prepare_next = [&] {
            ++stage.packet.view.frame_index;
            stage.submitted.assign({{1, static_cast<float>(stage.packet.view.frame_index)}});
            stage.prepare();
        };
        draw();
        draw();
        last_poses expected{last_pose{2.0F, mesh_bones}};
        SUBCASE("recorded") {}
        SUBCASE("a second view of one Begin reads what the first one read") {
            stage.prepare();
            CHECK(stage.read() == last_poses{last_pose{1.0F, mesh_bones}});
            stage.frames.note_recorded();
        }
        SUBCASE("a repeated record leaves the generations where they are") { stage.frames.note_recorded(); }
        SUBCASE("a preparation that another one replaces") {
            ++stage.packet.view.frame_index;
            stage.submitted.assign({{1, 50.0F}, {2, 51.0F}});
            stage.prepare();
            --stage.packet.view.frame_index;
        }
        SUBCASE("draws that no record delivered arrive as the replay") {
            prepare_next();
            stage.missed.assign({{1, 3.0F}, {1, 3.5F}, {2, 4.0F, mesh_bones, KHAOZ_RENDER_RIGID_SHADOW_ONLY}});
            expected = {last_pose{3.5F, mesh_bones}};
        }
        SUBCASE("without the replay such a frame reads nothing") {
            prepare_next();
            expected = {std::nullopt};
        }
        SUBCASE("a frame whose Begin had motion off reads no replay") {
            prepare_next();
            stage.missed.assign({{1, 3.0F}});
            stage.packet.temporal.active_at_begin = 0;
            expected = {std::nullopt};
        }
        SUBCASE("a rigid replay leaves the skins on what was recorded") { stage.missed_rigid = {keyed_box({1, 9.0F})}; }
        SUBCASE("a recorded frame without motion ends every pose") {
            stage.packet.quality.flags = 0;
            draw();
            CHECK(stage.frames.current().images.motion.skins.empty());
            stage.packet.quality.flags = KHAOZ_RENDER_QUALITY_MOTION;
            draw();
            expected = {last_pose{4.0F, mesh_bones}};
        }
        SUBCASE("a camera cut hides them") {
            stage.packet.view.camera_cut = 1;
            expected = {std::nullopt};
        }
        prepare_next();
        CHECK(stage.read() == expected);
    }

    TEST_CASE("ARecordWithoutHistoryGivesEachSkinItsOwnPose") {
        motion_stage stage;
        stage.record({{1, 1.0F}, {2, 2.0F}});
        stage.record({{1, 3.0F}, {2, 4.0F}});
        const auto has_last = [](const std::optional<skin_pose>& pose) { return pose.has_value(); };
        const auto& motion = stage.frames.current().images.motion;
        CHECK(std::ranges::count_if(motion.skins, has_last) == 2);
        const auto own = motion.without_history();
        CHECK(own.skins.size() == 2);
        CHECK(std::ranges::none_of(own.skins, has_last));
    }

    TEST_CASE("ASkinWhoseMeshIsGoneStillLeavesItsPose") {
        motion_stage stage;
        ++stage.packet.view.frame_index;
        stage.submitted.assign({{1, 1.0F}});
        stage.submitted.rows.front().mesh_key = gone_mesh;
        stage.prepare();
        CHECK(stage.read().empty());
        CHECK(stage.diagnostics().keyed_skinned == 1);
        stage.frames.note_recorded();
        stage.record({{1, 2.0F}});
        CHECK(stage.read() == last_poses{last_pose{1.0F, mesh_bones}});
    }
}
