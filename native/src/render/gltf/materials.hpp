#pragma once

#include "document.hpp"
#include "tables.hpp"
#include "work.hpp"

#include <array>
#include <cstddef>
#include <optional>
#include <span>
#include <string_view>

// What a part draws with, by the rules of the managed loader. Nothing is decoded or copied.
namespace khaoz::render::gltf {

struct material_record {
    std::optional<image_index> base_color;
    std::optional<image_index> normal;
    std::optional<image_index> metallic_roughness;
    std::optional<image_index> emissive; // only beside a factor that is not zero
    float alpha_cutoff = 0;              // zero draws opaque
    std::array<float, 3> emissive_factor{};
    std::uint32_t textured = 0;
};

// Without a material every map is absent and every number zero.
[[nodiscard]] material_record material_record_of(const loaded_document& document,
                                                 std::optional<material_index> material);

// The material of the loads that give one mesh and one set of maps.
[[nodiscard]] std::optional<material_index> single_material(const loaded_document& document, work_count& work);

// The encoded bytes of one image where they are: in the model file, in a data uri of the document or in a given file.
struct material_image {
    std::span<const std::byte> bytes;
    byte_origin origin = byte_origin::none;
    std::string_view uri;    // of an external file, as the text states it
    std::size_t request = 0; // of an external file
};

// Valid as long as the document and what it borrows.
[[nodiscard]] material_image image_of(const loaded_document& document, image_index image);

} // namespace khaoz::render::gltf
