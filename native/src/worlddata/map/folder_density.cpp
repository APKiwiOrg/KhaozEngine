#include "folder_density.hpp"

#include "../common/base64.hpp"
#include "folder_scene_loads.hpp"

#include <cstddef>
#include <span>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

const folder_chunk* chunk_of(folder_scene_loads& loads, std::string_view layer, foliage::coord key) {
    return loads.settled([&](folder_scene_rows&) { return loads.chunks().chunk(layer, key); });
}

} // namespace

const foliage::layer* folder_density::find_layer(std::string_view layer_id) const {
    return loads_.chunks().layer(layer_id);
}

std::optional<foliage::density_location> folder_density::lookup(std::string_view layer_id, foliage::coord key) const {
    const auto* found = chunk_of(loads_, layer_id, key);
    if (found == nullptr)
        return std::nullopt;
    return foliage::density_location{found->layer, &found->chunk, nullptr};
}

foliage::density_read folder_density::read(std::string_view layer_id, foliage::coord key,
                                           std::uint64_t& file_reads) const {
    const auto* found = chunk_of(loads_, layer_id, key);
    file_reads += loads_.counts().plants - std::exchange(counted_, loads_.counts().plants);
    if (found == nullptr)
        return {foliage::density_read_status::absent};
    auto bytes = std::make_shared<std::vector<std::byte>>();
    // Whoever loads the file decodes every chunk of it once, for its hash.
    if (!decode_base64(found->density, *bytes, base64_mode::json_byte_array) || bytes->size() != foliage::density_bytes)
        return {foliage::density_read_status::invalid};
    const auto values = std::span(*bytes).first<foliage::density_bytes>();
    return {foliage::density_read_status::found, foliage::density_pack_row{key, found->chunk.sha256, values},
            std::move(bytes)};
}

} // namespace khaoz::worlddata::map
