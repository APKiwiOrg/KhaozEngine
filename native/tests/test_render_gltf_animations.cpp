#include "gltf_test_json.hpp"
#include "gltf_test_tables.hpp"
#include "render/gltf/animations.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace {

using namespace khaoz::test::gltf;
using khaoz::render::frame_vec3;
using khaoz::render::frame_vec4;

struct clip_fixture : skinned_triangle {
    clip_fixture() {
        tables.animations.resize(1);
        tables.animations[0].sampler_count = 1;
    }

    void channel(std::uint32_t sampler, std::uint32_t target, animated_property property) {
        tables.animations[0].channels.push_back({sampler, node(*this, target), property});
    }

    std::uint32_t sampler(accessor_index time, accessor_index output, interpolation mode) {
        tables.animation_samplers.push_back({time, output, mode});
        return tables.animations[0].sampler_count++;
    }
};

// One channel that names its node by a pointer. Both strings stand in the JSON text as they are.
struct pointer_row {
    std::string_view name;
    std::string_view pointer;
    std::string_view node_member;
    std::optional<std::int32_t> node; // of the scale track, nothing when the channel gives none
};

std::vector<std::byte> pointer_model(const pointer_row& row) {
    std::string text = R"json({"asset":{"version":"2.0"},"extensionsUsed":["KHR_animation_pointer"],"nodes":[{},{}],
"accessors":[{"componentType":5126,"count":1,"type":"SCALAR"},{"componentType":5126,"count":1,"type":"VEC3"}],
"animations":[{"samplers":[{"input":0,"output":1}],"channels":[{"sampler":0,"target":{)json";
    text += row.node_member;
    text += R"("path":"pointer","extensions":{"KHR_animation_pointer":{"pointer":")";
    text += row.pointer;
    return model_file(text + R"("}}}}]}]})");
}

loaded_document load_pointer_model(const pointer_row& row, work_count& work) {
    auto open = open_document(pointer_model(row), file_access::none, work);
    return load_document(std::move(open), {}, work);
}

} // namespace

TEST_SUITE("RenderGltfAnimations") {
    TEST_CASE("TrackOrderIncludesSkippedFirstChannelsAndKeepsReplacedDuration") {
        clip_fixture source;
        source.tables.animations[0].name = "walk";
        const auto old_time = source.floats(element_type::scalar, {1, 10});
        const auto longer = source.sampler(old_time, source.moves, interpolation::linear);
        const auto step = source.sampler(source.times, source.moves, interpolation::step);
        source.channel(0, 0, animated_property::weights);
        source.channel(0, 2, animated_property::weights);
        source.channel(0, 3, animated_property::scale);
        source.channel(longer, 2, animated_property::translation);
        source.channel(step, 2, animated_property::translation);
        source.channel(step, 3, animated_property::scale);
        source.channel(0, 3, animated_property::weights);
        source.tables.animations.push_back({});

        work_count work;
        const auto clips = read_animations(source.load(), work);
        REQUIRE(clips.size() == 2);
        CHECK(clips[0].name == "walk");
        CHECK(clips[0].duration == 10.0F);
        REQUIRE(clips[0].tracks.size() == 2);
        const auto& first = clips[0].tracks[0];
        const auto& second = clips[0].tracks[1];
        CHECK(first.node == 2);
        CHECK(second.node == 3);
        CHECK(first.channels == static_cast<std::uint32_t>(clip_channels::translation));
        CHECK(second.channels == static_cast<std::uint32_t>(clip_channels::scale));
        CHECK(first.translation.step == 1);
        CHECK(first.translation.count == 2);
        CHECK(clips[0].times.at(first.translation.first_time + 1) == 1.0F);
        CHECK(clips[0].vectors.at(second.scale.first_value + 1) == frame_vec3{1, 1, 1});
        CHECK(work.elements() == 8);
        CHECK(clips[1].name.empty());
        CHECK(clips[1].tracks.empty());
        CHECK(clips[1].duration == 0);
    }

    TEST_CASE("CubicChannelsUseTheMiddleKeyAndRotationsStayUnnormalized") {
        clip_fixture source;
        const auto cubic = source.floats(
            element_type::vec3, {100, 100, 100, 1, 2, 3, 101, 101, 101, 102, 102, 102, 4, 5, 6, 103, 103, 103});
        const auto quaternions =
            source.of(component_type::i16, element_type::vec4,
                      std::vector<std::int16_t>{0, 0, 0, 32767, -32768, 16384, 0, 8192}, view_target::none, true);
        source.channel(source.sampler(source.times, cubic, interpolation::cubic_spline), 2,
                       animated_property::translation);
        source.channel(source.sampler(source.times, quaternions, interpolation::linear), 2,
                       animated_property::rotation);

        work_count work;
        const auto clip = read_animations(source.load(), work).at(0);
        REQUIRE(clip.tracks.size() == 1);
        const auto& track = clip.tracks[0];
        CHECK(track.translation.step == 0);
        CHECK(track.translation.count == 2);
        CHECK(clip.vectors.at(track.translation.first_value) == frame_vec3{1, 2, 3});
        CHECK(clip.vectors.at(track.translation.first_value + 1) == frame_vec3{4, 5, 6});
        CHECK(clip.quaternions.at(track.rotation.first_value + 1) ==
              frame_vec4{-1.0F, 16384.0F / 32767.0F, 0, 8192.0F / 32767.0F});
    }

    TEST_CASE("DurationUsesTheLastKeyAndManagedMaximum") {
        clip_fixture source;
        source.channel(0, 2, animated_property::translation);
        source.put(source.times, 0, 9.0F);
        SUBCASE("Positive zero wins when the last key is negative zero") {
            source.put(source.times, 1, -0.0F);
            work_count work;
            const auto clip = read_animations(source.load(), work).at(0);
            CHECK(std::bit_cast<std::uint32_t>(clip.duration) == 0U);
            CHECK(std::bit_cast<std::uint32_t>(clip.times.at(1)) == 0x80000000U);
        }
        SUBCASE("A last key that is NaN remains the duration") {
            source.put(source.times, 1, std::numeric_limits<float>::quiet_NaN());
            work_count work;
            const auto clip = read_animations(source.load(), work).at(0);
            CHECK(std::bit_cast<std::uint32_t>(clip.duration) == std::bit_cast<std::uint32_t>(clip.times.at(1)));
        }
    }

    TEST_CASE("AnimationPointerResolvesOnlyTheNodeTransform") {
        // The number is read as int.Parse reads it, which is what the managed loader calls.
        constexpr std::array<pointer_row, 10> rows{{
            {"a node transform", "/nodes/1/scale", "", 1},
            {"another property of a node", "/nodes/0/extras", "", {}},
            {"a leading plus", "/nodes/+1/scale", "", 1},
            {"white space around the number", R"(/nodes/ \t1\n /scale)", "", 1},
            {"null characters after the number", R"(/nodes/1 \u0000\u0000/scale)", "", 1},
            {"white space after a null character", R"(/nodes/1\u0000 /scale)", "", {}},
            {"a second sign after the plus", "/nodes/+-1/scale", R"("node":0,)", {}},
            {"a second sign before zero", "/nodes/+-0/scale", "", {}},
            {"a negative index", "/nodes/-1/scale", "", {}},
            {"a node member ahead of the pointer", "/nodes/99/scale", R"("node":0,)", 0},
        }};
        for (const auto& row : rows) {
            INFO(row.name);
            work_count work;
            const auto clip = read_animations(load_pointer_model(row, work), work).at(0);
            std::vector<std::int32_t> nodes;
            for (const auto& track : clip.tracks) {
                CHECK(track.channels == static_cast<std::uint32_t>(clip_channels::scale));
                nodes.push_back(track.node);
            }
            std::vector<std::int32_t> expected;
            if (const auto node = row.node) {
                expected.push_back(*node);
            }
            CHECK(nodes == expected);
        }

        // Only the clips ask for the node, so the file itself loads.
        for (const std::string_view pointer : {"/nodes/99/translation", "/nodes/99/extras", "/nodes/99"}) {
            INFO("a pointer to a node the file does not have: " << pointer);
            std::optional<refusal> clips;
            const auto loading = refusal_of([&] {
                work_count work;
                const auto document = load_pointer_model({{}, pointer, "", {}}, work);
                clips = refusal_of([&] { static_cast<void>(read_animations(document, work)); });
            });
            CHECK_FALSE(loading);
            CHECK_REFUSAL(clips, (refusal{refusal_reason::index_out_of_range, gltf_table::animations, 0, 99, 2}));
        }
    }

    TEST_CASE("PresentCubicChannelCanHaveNoCompleteKey") {
        clip_fixture source;
        accessor_row incomplete;
        incomplete.count = 1;
        const auto output = source.add(incomplete);
        const auto sampler = source.sampler(source.times, output, interpolation::cubic_spline);
        source.channel(sampler, 2, animated_property::translation);

        work_count work;
        const auto clip = read_animations(source.load(), work).at(0);
        REQUIRE(clip.tracks.size() == 1);
        CHECK(clip.tracks[0].channels == static_cast<std::uint32_t>(clip_channels::translation));
        CHECK(clip.tracks[0].translation.count == 0);
        CHECK(clip.times.empty());
        CHECK(clip.vectors.empty());
    }

    TEST_CASE("SparseQuaternionRefusalIdentifiesItsSamplerAndAccessor") {
        clip_fixture source;
        accessor_row rotations;
        rotations.element = element_type::vec4;
        rotations.count = 2;
        rotations.sparse = sparse_row{1,
                                      source.values(std::vector<std::uint8_t>{1}),
                                      0,
                                      component_type::u8,
                                      source.values(std::vector<float>{0, 0, 0, 1}),
                                      0};
        const auto rotation = source.add(rotations);
        source.channel(source.sampler(source.times, rotation, interpolation::linear), 2, animated_property::rotation);
        const auto document = source.load();
        work_count work;
        CHECK_REFUSAL(
            refusal_of([&] { static_cast<void>(read_animations(document, work)); }),
            (refusal{refusal_reason::animation_sparse_rotation, gltf_table::animation_samplers, 1, rotation.get(), 0}));
    }
}
