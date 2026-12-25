#include "readback.hpp"
#include "gpu_call.hpp"
#include "recorder.hpp"

#include <algorithm>
#include <limits>

namespace khaoz::render::gfx {

namespace {

std::vector<uint8_t> map_pixels(const device& gpu, texture_handle staging, const texture_desc& desc,
                                uint64_t row_bytes) {
    std::vector<uint8_t> pixels(static_cast<size_t>(row_bytes * desc.height));
    const auto owner = gpu.borrow().id();
    khaoz_gpu_texture_mapping mapping{};
    const auto mapped = detail::call(operation::map_texture, khaoz_gpu_texture_try_map, owner, staging.id(), token{},
                                     KHAOZ_GPU_MAP_READ, &mapping);
    mapped.check();
    // Metal still maps after a loss, but the copy into these bytes never finished.
    if (mapped.refusal.reason == KHAOZ_GPU_REASON_DEVICE_LOST)
        throw error{operation::map_texture, KHAOZ_ERROR_FAULTED, mapped.refusal};
    if (mapping.data == nullptr)
        throw std::runtime_error("Synchronous texture readback returned no mapped bytes");

    const uint64_t last_byte = uint64_t{desc.height - 1} * mapping.row_pitch + row_bytes;
    const bool fits = row_bytes <= mapping.row_pitch && last_byte <= mapping.size_bytes;
    if (fits) {
        const auto* rows = static_cast<const uint8_t*>(mapping.data);
        for (size_t y = 0; y < desc.height; ++y)
            std::copy_n(rows + y * mapping.row_pitch, static_cast<size_t>(row_bytes), pixels.data() + y * row_bytes);
    }

    detail::checked(operation::unmap_texture, khaoz_gpu_texture_unmap, owner, staging.id());
    if (!fits)
        throw std::runtime_error("GPU mapping does not contain the requested texture rows");
    return pixels;
}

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
    const auto commands = gpu.create_commands();
    const recorder record{gpu.borrow(), commands.borrow()};
    record.begin();
    record.copy_texture(source, staging.borrow());
    record.end();
    gpu.submit(commands.borrow());
    return map_pixels(gpu, staging.borrow(), source_desc, row_bytes);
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

std::vector<uint8_t> read_rg16(const device& gpu, texture_handle source, const texture_desc& source_desc) {
    if (source_desc.format != pixel_format::rg16_float)
        throw std::invalid_argument("Motion readback requires RG16F pixels");
    return read_pixels(gpu, source, source_desc, 4);
}

std::vector<uint8_t> read_staged_rgba8(const device& gpu, texture_handle staging, const texture_desc& staging_desc) {
    if (staging_desc.format != pixel_format::rgba8_unorm || staging_desc.usage != texture_usage::staging)
        throw std::invalid_argument("Staged readback requires an RGBA8 staging texture");
    return map_pixels(gpu, staging, staging_desc, uint64_t{staging_desc.width} * 4);
}

} // namespace khaoz::render::gfx
