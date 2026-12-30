#pragma once

#include "gltf_test_json.hpp"

#include <cstddef>
#include <cstdint>
#include <cstring>
#include <initializer_list>
#include <string>
#include <vector>

// Two small models that between them use every part of the reader, for the runs that damage them and starve them.
namespace khaoz::test::gltf {

template <class Rows> uint32_t count_of(const Rows& rows) { return static_cast<uint32_t>(rows.size()); }

// The values packed after what the bytes already hold, padded to four.
template <class Value> void append(std::vector<std::byte>& bytes, std::initializer_list<Value> values) {
    for (const Value value : values) {
        const std::size_t at = bytes.size();
        bytes.resize(at + sizeof(Value));
        std::memcpy(bytes.data() + at, &value, sizeof(Value));
    }
    bytes.resize((bytes.size() + 3) / 4 * 4);
}

// Float attributes, morph targets, a sparse accessor without a view, images from a view, a file and a data uri.
inline std::vector<std::byte> rich_binary() {
    std::vector<std::byte> bytes;
    append<float>(bytes, {0, 0, 0, 1, 0, 0, 0, 1, 0});                        // 0: positions
    append<float>(bytes, {0, 0, 1, 7, 0, 0, 1, 7, 0, 0, 1, 7});               // 36: strided normals
    append<std::uint16_t>(bytes, {0, 1, 2});                                  // 84: indices
    append<std::uint8_t>(bytes, {0, 1, 0, 0, 0, 1, 0, 0, 1, 0, 0, 0});        // 92: joints
    append<float>(bytes, {0.5F, 0.5F, 0, 0, 1, 0, 0, 0, 0.25F, 0.75F, 0, 0}); // 104: weights
    for (int matrix = 0; matrix < 2; ++matrix)                                // 152: bind matrices
        append<float>(bytes, {1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1});
    append<float>(bytes, {0, 1});                                      // 280: times
    append<float>(bytes, {0, 0, 0, 1, 1, 1});                          // 288: moves
    append<std::uint16_t>(bytes, {1, 0});                              // 312: sparse keys, out of order
    append<float>(bytes, {0, 1, 0, 0, 0, 1});                          // 316: sparse values
    append<std::uint8_t>(bytes, {0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4}); // 340: png
    return bytes;
}

inline const std::string& rich_json() {
    static const std::string text = R"json({
"asset":{"version":"2.0","extras":{"note":"x","list":[1,2,{"a":null}]}},
"extensionsUsed":["KHR_materials_emissive_strength","KHR_texture_basisu"],
"scene":0,"scenes":[{"nodes":[0]}],
"nodes":[{"children":[1,2],"matrix":[1,0,0,0,0,1,0,0,0,0,1,0,1,2,3,1]},{"mesh":0,"skin":0},
{"children":[3],"translation":[1,2,3],"rotation":[0,0,0,1],"scale":[1,1,1]},{}],
"meshes":[{"primitives":[{"attributes":{"POSITION":0,"NORMAL":1,"JOINTS_0":3,"WEIGHTS_0":4},
"indices":2,"material":0,"mode":4,"targets":[{"POSITION":0}]}],"weights":[0.5]}],
"materials":[{"pbrMetallicRoughness":{"baseColorTexture":{"index":0},"baseColorFactor":[1,1,1,1]},
"normalTexture":{"index":0,"scale":1.5},"alphaMode":"BLEND",
"extensions":{"KHR_materials_emissive_strength":{"emissiveStrength":2}}}],
"textures":[{"source":0,"sampler":0,"extensions":{"KHR_texture_basisu":{"source":1}}}],
"samplers":[{"magFilter":9729,"wrapT":33648}],
"images":[{"bufferView":10,"mimeType":"image/png"},{"uri":"a/../b%20c.png"},{"uri":"data:image/jpeg;base64,/9j/"}],
"skins":[{"joints":[2,3],"inverseBindMatrices":5,"skeleton":2}],
"animations":[{"samplers":[{"input":6,"output":7,"interpolation":"STEP"}],
"channels":[{"sampler":0,"target":{"node":3,"path":"translation"}}]}],
"buffers":[{"byteLength":348}],
"bufferViews":[{"buffer":0,"byteLength":36,"target":34962},
{"buffer":0,"byteOffset":36,"byteLength":48,"byteStride":16,"target":34962},
{"buffer":0,"byteOffset":84,"byteLength":6,"target":34963},{"buffer":0,"byteOffset":92,"byteLength":12},
{"buffer":0,"byteOffset":104,"byteLength":48},{"buffer":0,"byteOffset":152,"byteLength":128},
{"buffer":0,"byteOffset":280,"byteLength":8},{"buffer":0,"byteOffset":288,"byteLength":24},
{"buffer":0,"byteOffset":312,"byteLength":4},{"buffer":0,"byteOffset":316,"byteLength":24},
{"buffer":0,"byteOffset":340,"byteLength":8}],
"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[1,1,0]},
{"bufferView":1,"byteOffset":0,"componentType":5126,"count":3,"type":"VEC3"},
{"bufferView":2,"componentType":5123,"count":3,"type":"SCALAR"},
{"bufferView":3,"componentType":5121,"count":3,"type":"VEC4"},
{"bufferView":4,"componentType":5126,"count":3,"type":"VEC4"},
{"bufferView":5,"componentType":5126,"count":2,"type":"MAT4"},
{"bufferView":6,"componentType":5126,"count":2,"type":"SCALAR"},
{"componentType":5126,"count":2,"type":"VEC3","sparse":{"count":2,
"indices":{"bufferView":8,"componentType":5123},"values":{"bufferView":9}}}]
})json";
    return text;
}

// Quantised and normalised attributes, two joint and weight sets, tangents, signed scalars, sparse parts over base
// data with u8 and u32 keys, u8 and u32 indices and a buffer in a data uri.
inline std::vector<std::byte> varied_binary() {
    std::vector<std::byte> bytes;
    append<std::int16_t>(bytes, {0, 0, 0, 0, 32767, 0, 0, 0, 0, 32767, 0, 0});     // 0: positions, stride 8
    append<std::int8_t>(bytes, {0, 0, 127, 0, 0, 0, 127, 0, 0, 0, 127, 0});        // 24: normals, stride 4
    append<std::int8_t>(bytes, {127, 0, 0, 127, 127, 0, 0, -127, 127, 0, 0, 127}); // 36: tangents
    append<std::uint16_t>(bytes, {0, 1, 0, 0, 0, 1, 0, 0, 1, 0, 0, 0});            // 48: first joints
    append<std::uint8_t>(bytes, {0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0});             // 72: second joints
    append<std::uint8_t>(bytes, {128, 0, 0, 0, 255, 0, 0, 0, 100, 55, 0, 0});      // 84: first weights
    append<std::uint8_t>(bytes, {127, 0, 0, 0, 0, 0, 0, 0, 100, 0, 0, 0});         // 96: second weights
    append<std::uint8_t>(bytes, {0, 1, 2});                                        // 108: indices
    append<std::int8_t>(bytes, {-1, 0, 5, -128});                                  // 112: signed bytes
    append<std::int16_t>(bytes, {-300, 7});                                        // 116: signed shorts
    append<float>(bytes, {0, 0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 3});                    // 120: base of a sparse accessor
    append<std::uint8_t>(bytes, {1, 3});                                           // 168: u8 keys
    append<float>(bytes, {4, 4, 4, 5, 5, 5});                                      // 172: their values
    append<std::uint32_t>(bytes, {0, 2});                                          // 196: u32 keys
    append<std::uint32_t>(bytes, {9, 4'000'000'000U});                             // 204: their values
    append<std::int16_t>(bytes, {0, 0, 0, 32767, 0, 0, 0, 32767});                 // 212: rotations
    append<std::uint32_t>(bytes, {0, 1, 2});                                       // 228: u32 indices
    return bytes;
}

inline const std::string& varied_json() {
    static const std::string text = R"json({
"asset":{"version":"2.0"},
"extensionsUsed":["KHR_mesh_quantization","KHR_materials_emissive_strength"],
"extensionsRequired":["KHR_mesh_quantization"],
"scene":0,"scenes":[{"nodes":[0]}],
"nodes":[{"children":[1,2],"translation":[0,1,0],"rotation":[0,0,0,1],"scale":[2,2,2]},{"mesh":0,"skin":0},
{"children":[3]},{}],
"meshes":[{"primitives":[{"attributes":{"POSITION":0,"NORMAL":1,"TANGENT":2,"JOINTS_0":3,"JOINTS_1":4,
"WEIGHTS_0":5,"WEIGHTS_1":6},"indices":7,"material":0}]},
{"primitives":[{"attributes":{"POSITION":0},"indices":14}]}],
"materials":[{"pbrMetallicRoughness":{"baseColorFactor":[0.5,0.5,0.5,1],"metallicFactor":0.25},
"extensions":{"KHR_materials_emissive_strength":{"emissiveStrength":0.5}}}],
"skins":[{"joints":[2,3]}],
"animations":[{"samplers":[{"input":12,"output":11}],"channels":[{"target":{"node":3,"path":"rotation"}}]}],
"buffers":[{"byteLength":240},{"byteLength":8,"uri":"data:application/octet-stream;base64,AAAAAAAAgD8="}],
"bufferViews":[{"buffer":0,"byteLength":24,"byteStride":8,"target":34962},
{"buffer":0,"byteOffset":24,"byteLength":12,"byteStride":4,"target":34962},
{"buffer":0,"byteOffset":36,"byteLength":12,"target":34962},{"buffer":0,"byteOffset":48,"byteLength":24,"target":34962},
{"buffer":0,"byteOffset":72,"byteLength":12,"target":34962},{"buffer":0,"byteOffset":84,"byteLength":12,"target":34962},
{"buffer":0,"byteOffset":96,"byteLength":12,"target":34962},{"buffer":0,"byteOffset":108,"byteLength":3,"target":34963},
{"buffer":0,"byteOffset":112,"byteLength":4},{"buffer":0,"byteOffset":116,"byteLength":4},
{"buffer":0,"byteOffset":120,"byteLength":48},{"buffer":0,"byteOffset":168,"byteLength":2},
{"buffer":0,"byteOffset":172,"byteLength":24},{"buffer":0,"byteOffset":196,"byteLength":8},
{"buffer":0,"byteOffset":204,"byteLength":8},{"buffer":0,"byteOffset":212,"byteLength":16},
{"buffer":1,"byteLength":8},{"buffer":0,"byteOffset":228,"byteLength":12,"target":34963}],
"accessors":[{"bufferView":0,"componentType":5122,"normalized":true,"count":3,"type":"VEC3",
"min":[0,0,0],"max":[32767,32767,0]},
{"bufferView":1,"componentType":5120,"normalized":true,"count":3,"type":"VEC3"},
{"bufferView":2,"componentType":5120,"normalized":true,"count":3,"type":"VEC4"},
{"bufferView":3,"componentType":5123,"count":3,"type":"VEC4"},
{"bufferView":4,"componentType":5121,"count":3,"type":"VEC4"},
{"bufferView":5,"componentType":5121,"normalized":true,"count":3,"type":"VEC4"},
{"bufferView":6,"componentType":5121,"normalized":true,"count":3,"type":"VEC4"},
{"bufferView":7,"componentType":5121,"count":3,"type":"SCALAR"},
{"bufferView":8,"componentType":5120,"count":4,"type":"SCALAR","min":[-128],"max":[5]},
{"bufferView":9,"componentType":5122,"count":2,"type":"SCALAR","min":[-300],"max":[7]},
{"bufferView":10,"componentType":5126,"count":4,"type":"VEC3","sparse":{"count":2,
"indices":{"bufferView":11,"componentType":5121},"values":{"bufferView":12}}},
{"bufferView":15,"componentType":5122,"normalized":true,"count":2,"type":"VEC4"},
{"bufferView":16,"componentType":5126,"count":2,"type":"SCALAR"},
{"componentType":5125,"count":3,"type":"SCALAR","sparse":{"count":2,
"indices":{"bufferView":13,"componentType":5125},"values":{"bufferView":14}}},
{"bufferView":17,"componentType":5125,"count":3,"type":"SCALAR"}]
})json";
    return text;
}

} // namespace khaoz::test::gltf
