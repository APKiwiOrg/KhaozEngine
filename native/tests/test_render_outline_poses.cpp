#include "render/frame_packet.hpp"
#include "render/outline_rows.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <vector>

namespace {

using namespace khaoz::render;

constexpr uint64_t rigid_mesh = 5;
constexpr uint64_t body = 7;
constexpr uint64_t limb = 8;
constexpr uint64_t unposable_mesh = 9;
constexpr uint64_t gone = 99;
constexpr uint32_t body_bones = 2;
constexpr uint32_t limb_bones = 3;

rest_vertex vertex_at(float x, std::array<float, 4> bones) {
    rest_vertex vertex{};
    vertex.position = {x, 0.7F, -1.3F};
    vertex.normal = {0.48F, 0.6F, 0.64F};
    vertex.weights = {0.4F, 0.3F, 0.2F, 0.1F};
    std::ranges::transform(bones, vertex.bones.begin(), [](float bone) { return std::bit_cast<uint32_t>(bone); });
    return vertex;
}

struct skin_meshes {
    std::array<rest_vertex, 2> body_vertices{vertex_at(1.1F, {0, 1, 0, 1}), vertex_at(1.9F, {1, 0, 1, 0})};
    std::array<rest_vertex, 3> limb_vertices{vertex_at(2.3F, {2, 1, 0, 1}), vertex_at(-0.9F, {0, 2, 1, 1}),
                                             vertex_at(0.3F, {0, 0, limb_bones, KHAOZ_RENDER_MAX_SKIN_BONES - 1})};
    std::array<rest_vertex, 2> unposable_vertices{vertex_at(0.0F, {0, 0, 0, 0}),
                                                  vertex_at(0.0F, {0, 0, 0, KHAOZ_RENDER_MAX_SKIN_BONES})};
    rest_pose body_rest{std::as_bytes(std::span{body_vertices})};
    rest_pose limb_rest{std::as_bytes(std::span{limb_vertices})};
    rest_pose unposable_rest{std::as_bytes(std::span{unposable_vertices})};

    [[nodiscard]] skinned_mesh_lookup lookup() const {
        return {this, [](const void* context, uint64_t key) noexcept -> std::optional<skinned_mesh_facts> {
                    const auto& meshes = *static_cast<const skin_meshes*>(context);
                    switch (key) {
                    case body:
                        return skinned_mesh_facts{body_bones, 0.5F, {}, &meshes.body_rest};
                    case limb:
                        return skinned_mesh_facts{limb_bones, 0.0F, {}, &meshes.limb_rest};
                    case unposable_mesh:
                        return skinned_mesh_facts{body_bones, 0.0F, {}, &meshes.unposable_rest};
                    default:
                        return std::nullopt;
                    }
                }};
    }
};

struct bone_range {
    uint32_t first;
    uint32_t count;
};

khaoz_render_outline_part skin(uint64_t mesh, bone_range bones) {
    khaoz_render_outline_part part{};
    part.mesh_key = mesh;
    part.kind = KHAOZ_RENDER_OUTLINE_SKINNED;
    part.first_bone = bones.first;
    part.bone_count = bones.count;
    return part;
}

khaoz_render_outline_part dissolved(khaoz_render_outline_part part) {
    part.dissolve = 1.0F;
    return part;
}

khaoz_render_outline_part rigid() {
    khaoz_render_outline_part part{};
    part.mesh_key = rigid_mesh;
    return part;
}

constexpr uint32_t stream_bones = 6;

std::array<khaoz_render_bone_matrix, stream_bones> bone_stream() {
    std::array<khaoz_render_bone_matrix, stream_bones> bones{};
    for (float next = 0.25F; auto& bone : bones)
        for (auto& lane : bone.matrix)
            lane = next += 0.375F;
    return bones;
}

bool same_bone(const khaoz_render_bone_matrix& left, const khaoz_render_bone_matrix& right) {
    return std::ranges::equal(left.matrix, right.matrix);
}

struct pose_stage {
    skin_meshes meshes;
    std::array<khaoz_render_bone_matrix, stream_bones> bones = bone_stream();
    std::array<khaoz_render_outline_group, 1> groups{};
    outline_images images;

    void pack(std::span<const khaoz_render_outline_part> parts, khaoz_render_skinning_settings skinning) {
        groups[0].part_count = static_cast<uint32_t>(parts.size());
        frame_packet packet;
        packet.outline_groups = std::as_bytes(std::span{groups});
        packet.outline_parts = std::as_bytes(parts);
        packet.outline_bones = std::as_bytes(std::span{bones});
        packet.outline_meshes.resolve_cutoff = [](const void*, uint64_t key) noexcept {
            return key == rigid_mesh ? std::optional{0.0F} : std::nullopt;
        };
        packet.outline_meshes.skins = meshes.lookup();
        packet.skinning = skinning;
        images.pack(packet, std::array<float, 16>{}, false);
    }

    void check_part(std::size_t index, uint64_t mesh, outline_geometry geometry, uint32_t pose) const {
        CAPTURE(index);
        REQUIRE(index < images.parts.size());
        CHECK(images.parts[index].mesh_key == mesh);
        CHECK(images.parts[index].geometry == geometry);
        CHECK(images.parts[index].pose == pose);
    }
};

} // namespace

TEST_SUITE("RenderOutlinePoses") {
    TEST_CASE("EverySkinAndEveryPoseFitsTheBufferOfItsArm") {
        // A 32-bit size names 67,108,863 bones or vertices of 64 bytes, one less than 1024 skins of this mesh deform.
        constexpr uint32_t mesh_vertices = 65'536;
        constexpr uint32_t count = 1024;
        const std::vector<rest_vertex> vertices(mesh_vertices);
        const rest_pose rest{std::as_bytes(std::span{vertices})};
        const skinned_mesh_lookup meshes{
            &rest, [](const void* context, uint64_t) noexcept -> std::optional<skinned_mesh_facts> {
                return skinned_mesh_facts{body_bones, 0.0F, {}, static_cast<const rest_pose*>(context)};
            }};

        khaoz_render_skinned_instance row{};
        row.bone_count = body_bones;
        const std::vector rows(count, row);
        const auto check_rows = [&](std::size_t first, bool on_cpu) {
            return check_skinned_rows(std::as_bytes(std::span{rows}.first(first)), body_bones, meshes, on_cpu);
        };
        CHECK_FALSE(check_rows(count, false).has_value());
        CHECK_FALSE(check_rows(count - 1, true).has_value());
        const auto skins = check_rows(count, true).value_or(skinned_row_failure{});
        CHECK(skins.reason == KHAOZ_RENDER_REASON_BLOCK_COUNT);
        CHECK(skins.row == count - 1);
        CHECK(skins.expected == mesh_vertices - 1);
        CHECK(skins.actual == mesh_vertices);

        std::vector parts(512, skin(body, {0, body_bones}));
        std::vector<khaoz_render_outline_group> groups(count);
        const auto check_groups = [&](std::size_t first, uint32_t shared, bool on_cpu) {
            for (auto& group : groups)
                group.part_count = shared;
            return check_outline_room({std::as_bytes(std::span{groups}.first(first)), std::as_bytes(std::span{parts})},
                                      meshes, on_cpu);
        };
        CHECK_FALSE(check_groups(count - 1, 1, true).has_value());
        const auto deformed = check_groups(count, 1, true).value_or(outline_room_failure{});
        CHECK(deformed.group == count - 1);
        CHECK(deformed.expected == mesh_vertices - 1);
        CHECK(deformed.actual == mesh_vertices);

        // A pose for the vertex shader takes 128 bones whatever its mesh has, so 524,287 of them fit.
        CHECK_FALSE(check_groups(count - 1, 512, false).has_value());
        const auto posed = check_groups(count, 512, false).value_or(outline_room_failure{});
        CHECK(posed.group == count - 1);
        CHECK(posed.expected == KHAOZ_RENDER_MAX_SKIN_BONES - 1);
        CHECK(posed.actual == KHAOZ_RENDER_MAX_SKIN_BONES);
        for (auto& part : parts)
            part = dissolved(part);
        CHECK_FALSE(check_groups(count, 512, false).has_value());
        CHECK_FALSE(check_groups(count, 512, true).has_value());
    }

    TEST_CASE("EachDrawnSkinOfTheVertexShaderTakesAPaletteThatEndsInIdentities") {
        constexpr khaoz_render_bone_matrix identity{{1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1}};
        pose_stage stage;
        const auto check_palette = [&](std::size_t slot, bone_range bones) {
            CAPTURE(slot);
            const auto palette = std::span{stage.images.poses.palettes[slot]};
            const auto source = std::span{stage.bones}.subspan(bones.first, bones.count);
            CHECK(std::ranges::equal(palette.first(bones.count), source, same_bone));
            CHECK(std::ranges::all_of(palette.subspan(bones.count),
                                      [&](const auto& bone) { return same_bone(bone, identity); }));
        };
        stage.pack(std::array{rigid(), skin(limb, {3, limb_bones}), dissolved(skin(body, {0, body_bones})),
                              skin(gone, {UINT32_MAX, UINT32_MAX}), skin(body, {1, body_bones})},
                   {});
        CHECK(stage.images.supported);
        CHECK(stage.images.slots.size() == 3);
        CHECK(stage.images.slots.back().params[0] == 0.5F);
        CHECK(stage.images.parts.size() == 3);
        stage.check_part(0, rigid_mesh, outline_geometry::rigid, 0);
        stage.check_part(1, limb, outline_geometry::posed, 0);
        stage.check_part(2, body, outline_geometry::posed, 1);
        CHECK(stage.images.poses.vertices.empty());
        REQUIRE(stage.images.poses.palettes.size() == 2);
        check_palette(0, {3, limb_bones});
        check_palette(1, {1, body_bones});

        // A slot that held more bones before keeps none of them.
        stage.pack(std::array{skin(body, {4, body_bones})}, {});
        REQUIRE(stage.images.poses.palettes.size() == 1);
        check_palette(0, {4, body_bones});
    }

    TEST_CASE("EachDrawnSkinOfTheCpuWritesItsVerticesBehindTheOnesBefore") {
        pose_stage stage;
        const std::array parts{skin(body, {4, body_bones}), rigid(), dissolved(skin(body, {0, body_bones})),
                               skin(gone, {0, 0}), skin(limb, {1, limb_bones})};
        std::array<std::array<deformed_vertex, 5>, 2> written{};
        for (const uint32_t fused : {0U, 1U}) {
            CAPTURE(fused);
            stage.pack(parts, {.cpu_skinning = 1, .fused_transforms = fused});
            CHECK(stage.images.parts.size() == 3);
            stage.check_part(0, body, outline_geometry::deformed, 0);
            stage.check_part(1, rigid_mesh, outline_geometry::rigid, 0);
            stage.check_part(2, limb, outline_geometry::deformed, 2);
            CHECK(stage.images.poses.palettes.empty());

            // The last vertex of the limb needs bones past its mesh. They are identities, as in the vertex shader.
            const auto bones = std::span{stage.bones};
            auto& expected = written.at(fused);
            deform_skin(stage.meshes.body_rest, bones.subspan(4, body_bones), fused != 0, std::span{expected}.first(2));
            deform_skin(stage.meshes.limb_rest, bones.subspan(1, limb_bones), fused != 0,
                        std::span{expected}.subspan(2));
            CHECK(std::ranges::equal(std::as_bytes(std::span{stage.images.poses.vertices}),
                                     std::as_bytes(std::span{expected})));
        }
        CHECK_FALSE(std::ranges::equal(std::as_bytes(std::span{written[0]}), std::as_bytes(std::span{written[1]})));

        stage.pack(std::array{skin(body, {4, body_bones})}, {.cpu_skinning = 1, .fused_transforms = 1});
        CHECK(stage.images.poses.vertices.size() == 2);
        stage.pack(parts, {});
        CHECK(stage.images.poses.vertices.empty());
        CHECK(stage.images.poses.palettes.size() == 2);
    }

    TEST_CASE("ABonePastEveryPaletteLeavesAnOutlineTheCpuCannotDeform") {
        pose_stage stage;
        const std::array parts{skin(body, {0, body_bones}), skin(unposable_mesh, {0, body_bones})};
        stage.pack(parts, {.cpu_skinning = 1, .fused_transforms = 0});
        const auto unposable = stage.images.poses.unposable.value_or(unposable_skin{});
        CHECK(unposable.mesh_key == unposable_mesh);
        CHECK(unposable.vertex == 1);
        CHECK(stage.images.poses.vertices.empty());
        stage.pack(std::array{parts[0], dissolved(parts[1])}, {.cpu_skinning = 1, .fused_transforms = 0});
        CHECK_FALSE(stage.images.poses.unposable);
        CHECK(stage.images.poses.vertices.size() == 2);
        stage.pack(parts, {});
        CHECK_FALSE(stage.images.poses.unposable);
    }

    TEST_CASE("ASkinThatDrawsBringsThePoseOfItsMeshInsideTheStream") {
        struct pose_packet {
            khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(pose_packet), 4};
            std::array<khaoz_render_packet_block, 4> blocks{{
                {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(pose_packet, view), sizeof(view), 1, sizeof(view), 0},
                {KHAOZ_RENDER_BLOCK_OUTLINE_GROUPS, offsetof(pose_packet, group), sizeof(group), 1, sizeof(group), 0},
                {KHAOZ_RENDER_BLOCK_OUTLINE_PARTS, offsetof(pose_packet, parts), sizeof(parts), 2,
                 sizeof(khaoz_render_outline_part), 0},
                {KHAOZ_RENDER_BLOCK_OUTLINE_BONES, offsetof(pose_packet, bones), sizeof(bones), stream_bones,
                 sizeof(khaoz_render_bone_matrix), 0},
            }};
            khaoz_render_frame_view view{};
            khaoz_render_outline_group group{};
            std::array<khaoz_render_outline_part, 2> parts{};
            std::array<khaoz_render_bone_matrix, stream_bones> bones{};
        } packet;
        struct pose_case {
            khaoz_render_outline_part part;
            uint32_t block;
            uint64_t expected;
            uint64_t actual;
        };
        constexpr uint32_t rows = KHAOZ_RENDER_BLOCK_OUTLINE_PARTS;
        constexpr uint32_t stream = KHAOZ_RENDER_BLOCK_OUTLINE_BONES;
        constexpr uint32_t beyond = KHAOZ_RENDER_MAX_SKIN_BONES + 1;
        auto unused = rigid();
        unused.first_bone = unused.bone_count = UINT32_MAX;
        const std::array cases{
            pose_case{skin(body, {stream_bones - body_bones, body_bones}), 0, 0, 0},
            pose_case{skin(body, {stream_bones - body_bones + 1, body_bones}), stream, stream_bones, stream_bones + 1},
            pose_case{skin(body, {UINT32_MAX, body_bones}), stream, stream_bones, uint64_t{UINT32_MAX} + body_bones},
            pose_case{skin(body, {0, body_bones + 1}), rows, body_bones, body_bones + 1},
            pose_case{skin(body, {0, beyond}), rows, KHAOZ_RENDER_MAX_SKIN_BONES, beyond},
            pose_case{skin(gone, {UINT32_MAX, beyond}), 0, 0, 0},
            pose_case{dissolved(skin(body, {UINT32_MAX, beyond})), 0, 0, 0},
            pose_case{unused, 0, 0, 0},
        };
        const skin_meshes meshes;
        packet.parts[0] = skin(limb, {0, limb_bones});
        frame_packet decoded;
        khaoz_render_refusal refusal{};
        const auto check = [&](const pose_case& subject, uint32_t part, uint32_t block_index) {
            refusal = {};
            const bool accepted = read_frame_packet(&packet, sizeof(packet), decoded, refusal, meshes.lookup());
            CHECK(accepted == (subject.block == 0));
            CHECK(refusal.expected == subject.expected);
            CHECK(refusal.actual == subject.actual);
            CHECK(refusal.block_kind == subject.block);
            if (accepted)
                return;
            CHECK(refusal.reason == KHAOZ_RENDER_REASON_OUTLINE_PART_BONES);
            CHECK(refusal.descriptor_value == part);
            CHECK(refusal.block_index == block_index);
        };
        for (const auto& subject : cases) {
            CAPTURE(subject.part.first_bone);
            CAPTURE(subject.part.bone_count);
            packet.parts[1] = subject.part;
            check(subject, 1, subject.block == stream ? 3 : 2);
        }
        packet.header.block_count = 3;
        check({{}, stream, 0, limb_bones}, 0, KHAOZ_RENDER_PACKET_NO_BLOCK);
    }
}
