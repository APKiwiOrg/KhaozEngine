#pragma once

#include <cstddef>
#include <cstdint>
#include <initializer_list>
#include <span>

namespace khaoz::render::gltf {

// unreadable is an absent map for the model and never a refusal.
enum class image_kind : std::uint8_t { unreadable, png, jpeg };

// By the first bytes alone, whatever the file says the image is.
[[nodiscard]] inline image_kind sniff_image(std::span<const std::byte> bytes) noexcept {
    const auto starts = [&](std::initializer_list<unsigned> magic) {
        if (bytes.size() < magic.size())
            return false;
        std::size_t index = 0;
        for (const unsigned value : magic) {
            if (std::to_integer<unsigned>(bytes[index++]) != value)
                return false;
        }
        return true;
    };
    if (starts({0x89, 0x50, 0x4E, 0x47}))
        return image_kind::png;
    return starts({0xFF, 0xD8}) ? image_kind::jpeg : image_kind::unreadable;
}

} // namespace khaoz::render::gltf
