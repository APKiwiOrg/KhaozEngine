#pragma once

#include "refusal.hpp"

#include <cstddef>
#include <cstdint>
#include <span>
#include <string>
#include <string_view>
#include <vector>

// The two kinds of uri a buffer or an image can have. The reader opens no file.
namespace khaoz::render::gltf {

[[nodiscard]] bool is_data_uri(std::string_view uri) noexcept;

// The bytes of a base64 data uri with one of these media types.
[[nodiscard]] std::vector<std::byte> decode_data_uri(std::string_view uri,
                                                     std::span<const std::string_view> media_types, subject at);

struct relative_path {
    std::string path;            // normalised, with its leading parent steps
    std::uint32_t levels_up = 0; // how far above the folder of the model it starts
};

// A path beside the model, percent decoded once. Refuses a rooted one and one that holds a colon, a backslash or a
// control character, which covers drives, schemes and streams. On every platform alike it also refuses a part that is
// a Windows device name or ends in a dot or a space.
[[nodiscard]] relative_path path_of_uri(std::string_view uri, subject at);

} // namespace khaoz::render::gltf
