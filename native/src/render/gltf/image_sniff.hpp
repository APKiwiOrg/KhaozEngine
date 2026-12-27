#pragma once

#include <cstddef>
#include <cstdint>
#include <initializer_list>
#include <span>

namespace khaoz::render::gltf {

// unreadable is an absent map for the model and never a refusal.
enum class image_kind : std::uint8_t { unreadable, png, jpeg };

[[nodiscard]] inline bool holds_at(std::span<const std::byte> bytes, std::size_t offset,
                                   std::initializer_list<unsigned> magic) noexcept {
    if (bytes.size() < offset + magic.size())
        return false;
    for (const unsigned value : magic) {
        if (std::to_integer<unsigned>(bytes[offset++]) != value)
            return false;
    }
    return true;
}

// By the first bytes alone, whatever the file says the image is.
[[nodiscard]] inline image_kind sniff_image(std::span<const std::byte> bytes) noexcept {
    if (holds_at(bytes, 0, {0x89, 0x50, 0x4E, 0x47}))
        return image_kind::png;
    return holds_at(bytes, 0, {0xFF, 0xD8}) ? image_kind::jpeg : image_kind::unreadable;
}

// Whether a material has an image at all, which is MemoryImage.IsValid of SharpGLTF: at least twelve bytes of PNG,
// JPEG, DDS, WebP or a KTX2 whose header passes its rules. Not every such image decodes.
[[nodiscard]] bool holds_image(std::span<const std::byte> bytes) noexcept;

} // namespace khaoz::render::gltf
