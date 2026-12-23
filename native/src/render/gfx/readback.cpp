#include "readback.hpp"
#include "gpu_call.hpp"
#include "recorder.hpp"

#include <algorithm>
#include <limits>

namespace khaoz::render::gfx {

namespace {

std::vector<uint8_t> read_pixels(const device& gpu, texture_handle source, const texture_desc& source_desc,
                                 uint32_t pixel_bytes) {
    if (source_desc.mip_levels != 1 || source_desc.array_layers != 1 || source_desc.sample_count != 1 ||
        source_desc.is_array || (detail::value(source_desc.usage) & detail::value(texture_usage::cubemap)) != 0 ||
        source_desc.width == 0 || source_desc.height == 0) {
        throw std::invalid_argument("Readback requires a single-level, single-sample 2D texture");
    }
    const uint64_t row_bytes = uint64_t{source_desc.width} * pixel_bytes;
    if (row_bytes > std::numeric_limits<size_t>::max() / source_desc.height) {
        throw std::length_error("Texture readback is too large for a packed CPU image");
    }

    const auto staging =
        gpu.create_texture({source_desc.width, source_desc.height, source_desc.format, texture_usage::staging});
    std::vector<uint8_t> pixels(static_cast<size_t>(row_bytes * source_desc.height));
    const auto commands = gpu.create_commands();
    const recorder record{gpu.borrow(), commands.borrow()};
    record.begin();
    record.copy_texture(source, staging.borrow());
    record.end();
    gpu.submit(commands.borrow());

    const auto owner = gpu.borrow().id();
    const auto image = staging.borrow().id();
    khaoz_gpu_texture_mapping mapping{};
    detail::checked(operation::map_texture, khaoz_gpu_texture_try_map, owner, image, token{}, KHAOZ_GPU_MAP_READ,
                    &mapping);
    if (mapping.data == nullptr)
        throw std::runtime_error("Synchronous texture readback returned no mapped bytes");

    const uint64_t last_byte = uint64_t{source_desc.height - 1} * mapping.row_pitch + row_bytes;
    const bool fits = row_bytes <= mapping.row_pitch && last_byte <= mapping.size_bytes;
    if (fits) {
        const auto* rows = static_cast<const uint8_t*>(mapping.data);
        for (size_t y = 0; y < source_desc.height; ++y)
            std::copy_n(rows + y * mapping.row_pitch, static_cast<size_t>(row_bytes), pixels.data() + y * row_bytes);
    }

    detail::checked(operation::unmap_texture, khaoz_gpu_texture_unmap, owner, image);
    if (!fits)
        throw std::runtime_error("GPU mapping does not contain the requested texture rows");
    return pixels;
}

} // namespace

std::vector<uint8_t> read_rgba(const device& gpu, texture_handle source, const texture_desc& source_desc) {
    if (source_desc.format == pixel_format::rgba8_unorm)
        return read_pixels(gpu, source, source_desc, 4);
    if (source_desc.format == pixel_format::rgba16_float)
        return read_pixels(gpu, source, source_desc, 8);
    throw std::invalid_argument("RGBA readback requires RGBA8 or RGBA16F pixels");
}

std::vector<uint8_t> read_r8(const device& gpu, texture_handle source, const texture_desc& source_desc) {
    if (source_desc.format != pixel_format::r8_unorm)
        throw std::invalid_argument("Mask readback requires R8 pixels");
    return read_pixels(gpu, source, source_desc, 1);
}

std::vector<uint8_t> read_r32(const device& gpu, texture_handle source, const texture_desc& source_desc) {
    if (source_desc.format != pixel_format::r32_float)
        throw std::invalid_argument("Distance readback requires R32Float pixels");
    return read_pixels(gpu, source, source_desc, 4);
}

} // namespace khaoz::render::gfx
