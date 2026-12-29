#pragma once

#include "gltf_test_support.hpp"
#include "render/gltf/document.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <optional>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::test::gltf {

using namespace khaoz::render::gltf;

// A GLB of the JSON text, padded with spaces, and a binary chunk when there are bytes.
inline std::vector<std::byte> model_file(std::string json, std::span<const std::byte> binary = {}) {
    json.resize((json.size() + 3) / 4 * 4, ' ');
    std::string bytes;
    for (const std::byte value : binary)
        bytes.push_back(static_cast<char>(value));
    bytes.resize((bytes.size() + 3) / 4 * 4, '\0');
    if (bytes.empty())
        return glb_of({{json_type, json}});
    return glb_of({{json_type, json}, {binary_type, bytes}});
}

// The text with one part of it exchanged. The part has to stand in it exactly once.
inline std::string with(std::string text, std::string_view from, std::string_view to) {
    const std::size_t at = text.find(from);
    if (at == std::string::npos || text.find(from, at + 1) != std::string::npos)
        throw std::logic_error("the part to exchange does not stand in the text once");
    return text.replace(at, from.size(), to);
}

// Three corners and three indices, 44 bytes.
inline std::vector<std::byte> triangle_bytes() {
    const std::array<float, 9> positions{0, 0, 0, 1, 0, 0, 0, 1, 0};
    const std::array<std::uint16_t, 4> indices{0, 1, 2, 0};
    std::vector<std::byte> bytes(sizeof(positions) + sizeof(indices));
    std::memcpy(bytes.data(), positions.data(), sizeof(positions));
    std::memcpy(bytes.data() + sizeof(positions), indices.data(), sizeof(indices));
    return bytes;
}

inline const std::string& triangle_json() {
    static const std::string text = R"json({
"asset":{"version":"2.0"},
"extensionsUsed":["KHR_materials_emissive_strength"],
"scene":0,
"scenes":[{"nodes":[0]}],
"nodes":[{"name":"root","translation":[0.1,0,0],"children":[1]},{"mesh":0}],
"meshes":[{"name":"tri","primitives":[{"attributes":{"POSITION":0},"indices":1,"material":0}]}],
"materials":[{"name":"wood","pbrMetallicRoughness":{"baseColorTexture":{"index":0},"metallicFactor":0.1},
"emissiveFactor":[0.1,0.2,0.3],"alphaMode":"mask","alphaCutoff":0.3,
"extensions":{"KHR_materials_emissive_strength":{"emissiveStrength":2.5}}}],
"textures":[{"source":0,"sampler":0}],
"samplers":[{"wrapS":33071}],
"images":[{"uri":"../textures/wood%20a.png"},{"uri":"data:image/png;base64,iVBORw0="}],
"skins":[{"joints":[0,1]}],
"animations":[{"samplers":[{"input":1,"output":0}],"channels":[{"target":{"node":1,"path":"translation"}}]}],
"buffers":[{"byteLength":44}],
"bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":6}],
"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[1,1,0]},
{"bufferView":1,"componentType":5123,"count":3,"type":"SCALAR"}]
})json";
    return text;
}

// Opens the file and loads it with the bytes given for its requests, and returns the refusal of either step.
inline std::optional<refusal> refusal_of_model(const std::vector<std::byte>& file,
                                               file_access access = file_access::files,
                                               std::span<const std::span<const std::byte>> files = {}) {
    return refusal_of([&] {
        work_count work;
        opened_document opened = open_document(file, access, work);
        std::vector<std::span<const std::byte>> given(files.begin(), files.end());
        given.resize(opened.requests.size());
        static_cast<void>(load_document(std::move(opened), given, work));
    });
}

} // namespace khaoz::test::gltf
