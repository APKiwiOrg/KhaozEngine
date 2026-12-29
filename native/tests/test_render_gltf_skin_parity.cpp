#include "common/matrix_inverse.hpp"
#include "doctest_skip.hpp"
#include "environment.hpp"
#include "gltf_test_coverage_facts.hpp"
#include "gltf_test_fixture_io.hpp"
#include "render/gltf/animations.hpp"
#include "render/gltf/coverage_source.hpp"
#include "render/gltf/document.hpp"
#include "render/gltf/geometry.hpp"
#include "render/gltf/refusal.hpp"
#include "render/gltf/skeleton.hpp"
#include "render/gltf/skinned_geometry.hpp"
#include "render/gltf/work.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <set>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace {

using namespace khaoz::test::gltf;
using khaoz::fp::runtime_math;

constexpr char fixture_root[] = "fixtures/gltf";
constexpr char player[] = "KhaozEngine.Showcase/assets/character/Player.glb";

std::string skeleton_row(const skeleton& rig) {
    auto names = fnv_start;
    for (const auto& name : rig.names) {
        const auto length = static_cast<std::uint32_t>(name.size());
        names = hash_bytes(std::as_bytes(std::span{&length, 1}), names);
        names = hash_bytes(std::as_bytes(std::span{name.data(), name.size()}), names);
    }
    const std::array hashes{hash_values(std::span{rig.parents}), hash_values(std::span{rig.rest_local}),
                            hash_values(std::span{rig.logical_nodes}), names,
                            hash_values(std::span{rig.joint_to_node})};
    auto result = "skeleton " + std::to_string(rig.parents.size()) + ' ' + std::to_string(rig.joint_to_node.size());
    for (const auto hash : hashes)
        result += ' ' + hexadecimal<16>(hash);
    return result + '\n';
}

std::string skin_rows(std::span<const skinned_part> parts, const skin_rig& rig) {
    std::string out = std::to_string(parts.size()) + '\n';
    for (const auto& part : parts) {
        out += std::to_string(part.vertices.size()) + ' ' + std::to_string(part.indices.size()) + ' ' +
               hexadecimal<16>(hash_values(std::span{part.vertices})) + ' ' +
               hexadecimal<16>(hash_values(std::span{part.indices})) + '\n';
    }
    return out + "rig " + std::to_string(rig.inverse_binds.size()) + ' ' +
           hexadecimal<16>(hash_values(std::span{rig.inverse_binds})) + ' ' +
           hexadecimal<16>(hash_values(std::span{rig.rest_world})) + '\n' + skeleton_row(rig.hierarchy);
}

std::string_view refusal_name(refusal_reason reason) {
    switch (reason) {
    case refusal_reason::no_skinned_mesh:
        return "NoSkinnedMesh";
    case refusal_reason::skin_joint_limit:
        return "SkinJointLimitExceeded";
    case refusal_reason::no_triangles:
        return "NoTriangles";
    case refusal_reason::incompatible_skin:
        return "incompatible";
    default:
        return {};
    }
}

template <class Write>
void append_result(std::string& out, std::string_view call, work_count baseline, const Write& write) {
    out += std::string{call} + ' ';
    try {
        out += write(baseline);
    } catch (const refused& error) {
        const auto reason = refusal_name(error.record().reason);
        INFO(static_cast<unsigned>(error.record().reason));
        REQUIRE_FALSE(reason.empty());
        out += std::string{reason} + '\n';
    }
}

template <class Value>
std::string key_row(const animation_clip& clip, const clip_track& track, clip_channels bit, const clip_channel& channel,
                    std::span<const Value> values) {
    if ((track.channels & static_cast<std::uint32_t>(bit)) == 0)
        return "absent\n";
    const auto times = std::span{clip.times}.subspan(channel.first_time, channel.count);
    return std::to_string(channel.count) + ' ' + std::to_string(channel.step) + ' ' +
           hexadecimal<16>(hash_values(times)) + ' ' +
           hexadecimal<16>(hash_values(values.subspan(channel.first_value, channel.count))) + '\n';
}

std::string encoded_name(std::string_view name) {
    if (name.empty())
        return "-";
    std::string encoded;
    for (const auto byte : std::as_bytes(std::span{name.data(), name.size()}))
        encoded += hexadecimal<2>(std::to_integer<unsigned>(byte));
    return encoded;
}

std::string clip_rows(std::span<const animation_clip> clips) {
    std::string out = "clips " + std::to_string(clips.size()) + '\n';
    for (const auto& clip : clips) {
        out += encoded_name(clip.name) + ' ' + hexadecimal<8>(std::bit_cast<std::uint32_t>(clip.duration)) + ' ' +
               std::to_string(clip.tracks.size()) + '\n';
        for (const auto& track : clip.tracks) {
            out += "track " + std::to_string(track.node) + '\n';
            const auto vectors = std::span{clip.vectors};
            out += key_row(clip, track, clip_channels::translation, track.translation, vectors);
            out += key_row(clip, track, clip_channels::rotation, track.rotation, std::span{clip.quaternions});
            out += key_row(clip, track, clip_channels::scale, track.scale, vectors);
        }
    }
    return out;
}

std::string skin_facts(const loaded_document& document, work_count baseline, runtime_math math) {
    std::string out;
    append_result(out, "flat", baseline, [&](auto& work) {
        const auto mesh = load_skinned(document, math, work);
        return skin_rows(std::span{&mesh.geometry, 1}, mesh.rig);
    });
    append_result(out, "parts", baseline, [&](auto& work) {
        const auto mesh = load_skinned_part_geometry(document, math, work);
        return skin_rows(mesh.parts, mesh.rig);
    });
    auto index_work = baseline;
    const auto indices = load_skinned_part_indices(document, index_work);
    out += "indices " + std::to_string(indices.size()) + '\n';
    for (const auto& part : indices)
        out += std::to_string(part.size()) + ' ' + hexadecimal<16>(hash_values(std::span{part})) + '\n';

    try {
        auto work = baseline;
        const auto hierarchy = load_attachment_skeleton(document, math, work);
        out += "attachment\n" + skeleton_row(hierarchy);
    } catch (const refused& error) {
        REQUIRE(error.record().reason == refusal_reason::no_skinned_mesh);
        out += "attachment none\n";
    }
    try {
        auto work = baseline;
        out += clip_rows(read_animations(document, work));
    } catch (const refused& error) {
        REQUIRE(error.record().reason == refusal_reason::index_out_of_range);
        out += "clips NodeOutOfRange\n";
    }

    append_result(out, "rigid-source", baseline, [&](auto& work) {
        coverage_source record;
        const auto parts = load_material_parts(document, math, work, {}, &record);
        return rigid_coverage_row(record, parts);
    });
    append_result(out, "skin-source", baseline, [&](auto& work) {
        coverage_source record;
        const auto mesh = load_skinned_part_geometry(document, math, work, {}, &record);
        return skin_coverage_row(record, mesh.parts);
    });
    return out;
}

void compare_skins(const arithmetic_case& arithmetic, const std::filesystem::path& root, std::string_view prefix,
                   std::set<std::string> remaining) {
    INFO(arithmetic.tag);
    const auto expected =
        lines_of(read_text(std::filesystem::path{fixture_root} / ("skin-" + std::string{arithmetic.tag} + ".txt")));
    REQUIRE_FALSE(expected.empty());
    REQUIRE(expected.front() == arithmetic.tag);
    for (auto line = expected.begin() + 1; line != expected.end();) {
        const auto& header = *line++;
        REQUIRE((header.starts_with("built ") || header.starts_with("repo ")));
        const auto end = std::find_if(line, expected.end(), [](const auto& row) {
            return row.starts_with("built ") || row.starts_with("repo ");
        });
        if (header.starts_with(prefix)) {
            INFO(header);
            const auto path = header.substr(prefix.size());
            REQUIRE(remaining.erase(path) == 1);
            const auto actual = read_model(root, path, [&](const auto& document, const auto& work) {
                return skin_facts(document, work, arithmetic.math);
            });
            const auto rows = lines_of(actual);
            const auto [left, right] = std::mismatch(line, end, rows.begin(), rows.end());
            INFO("managed: " << (left == end ? "" : *left));
            INFO("native:  " << (right == rows.end() ? "" : *right));
            CHECK((left == end && right == rows.end()));
        }
        line = end;
    }
    CHECK(remaining.empty());
}

void measure_player(const std::filesystem::path& file) {
    const auto bytes = read_file(file, limits::file_bytes.most);
    const auto read = [&] {
        work_count work;
        return load_document(open_document(bytes, file_access::none, work), {}, work);
    };
    const auto load = [&] {
        work_count work;
        const auto parts = load_skinned_part_geometry(read(), {true, true}, work);
        const auto clips = read_animations(read(), work);
        std::size_t count = 0;
        for (const auto& part : parts.parts)
            count += part.vertices.size();
        for (const auto& clip : clips)
            count += clip.tracks.size();
        return count;
    };
    const auto warm = load();
    std::array<double, 10> elapsed{};
    for (auto& value : elapsed) {
        const auto start = std::chrono::steady_clock::now();
        const auto count = load();
        value = std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count();
        CHECK(count == warm);
    }
    std::ranges::sort(elapsed);
    MESSAGE("Native Player.glb " << bytes.size() << " bytes, median " << (elapsed[4] + elapsed[5]) / 2 << " ms");
}

} // namespace

TEST_SUITE("RenderGltfSkinParity") {
    TEST_CASE("BuiltModelsMatchManagedSkinsAnimationsAndCoverage") {
        std::set<std::string> models;
        for (const auto& entry :
             std::filesystem::directory_iterator(std::filesystem::path{fixture_root} / "skin-models"))
            if (entry.is_regular_file() && entry.path().extension() == ".glb")
                models.insert("skin-models/" + entry.path().filename().generic_string());
        REQUIRE(models.size() == 17);
        for (const auto& arithmetic : arithmetic_forms)
            compare_skins(arithmetic, fixture_root, "built ", models);
    }
}

TEST_SUITE("RenderGltfSkinRepositoryModels") {
    TEST_CASE("PlayerMatchesManagedSkinsAnimationsAndCoverage") {
        const auto root = repository_root();
        if (!std::filesystem::exists(root / player)) {
            khaoz::test::skip_case("the repository character model is absent");
            return;
        }
        for (const auto& arithmetic : arithmetic_forms)
            compare_skins(arithmetic, root, "repo ", {player});
        if (khaoz::test::env_value("KHAOZ_GLTF_SKIN_BENCH") == "1")
            measure_player(root / player);
    }
}
