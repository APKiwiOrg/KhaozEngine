#include "image.hpp"
#include "gpu/handles.hpp"

#include <algorithm>
#include <bit>
#include <cctype>

namespace khaoz::metal {
using namespace gpu;
namespace {

constexpr auto staging = abi_u32(KHAOZ_GPU_TEXTURE_STAGING);
constexpr auto depth = abi_u32(KHAOZ_GPU_TEXTURE_DEPTH_STENCIL);
constexpr auto color = abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET);
constexpr auto sampled = abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED);
constexpr auto storage = abi_u32(KHAOZ_GPU_TEXTURE_STORAGE);
constexpr auto cube = abi_u32(KHAOZ_GPU_TEXTURE_CUBEMAP);
constexpr auto mipmapped = abi_u32(KHAOZ_GPU_TEXTURE_GENERATE_MIPMAPS);

MTL::SamplerAddressMode address_mode(uint32_t raw) {
    constexpr std::array modes{MTL::SamplerAddressModeRepeat, MTL::SamplerAddressModeMirrorRepeat,
                               MTL::SamplerAddressModeClampToEdge, MTL::SamplerAddressModeClampToBorderColor};
    if (raw >= modes.size()) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_SAMPLER_ADDRESS);
        details.invalid_value = raw;
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "Unknown Metal sampler address mode"};
    }
    return modes[raw];
}

bool can_sample_border(MTL::Device& adapter) {
    const auto* name = adapter.name();
    std::string label = name == nullptr ? "" : name->utf8String();
    std::ranges::transform(label, label.begin(), [](unsigned char c) { return char(std::tolower(c)); });
    // The paravirtual adapter advertises Mac2 but rejects border sampling under API validation.
    return adapter.supportsFamily(MTL::GPUFamilyMac2) && label.find("virtual") == std::string::npos;
}

} // namespace

[[noreturn]] void refuse_texture_format(const khaoz_gpu_texture_desc& desc, khaoz_gpu_handle id) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_TEXTURE_FORMAT_USAGE);
    details.subject = id;
    details.invalid_value = desc.format;
    details.required_usage = desc.usage;
    throw refusal_error{KHAOZ_ERROR_UNSUPPORTED, details,
                        "The Metal texture format cannot provide the requested usage"};
}

image_format pixel_format(uint32_t format, bool depth_usage) {
    switch (format) {
    case abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM):
        return {MTL::PixelFormatRGBA8Unorm, 4, false};
    case abi_u32(KHAOZ_GPU_FORMAT_R32_FLOAT):
        return {depth_usage ? MTL::PixelFormatDepth32Float : MTL::PixelFormatR32Float, 4, depth_usage};
    case abi_u32(KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT):
        return {MTL::PixelFormatDepth32Float_Stencil8, 8, true, true};
    case abi_u32(KHAOZ_GPU_FORMAT_D24_UNORM_S8_UINT):
        return {MTL::PixelFormatDepth24Unorm_Stencil8, 4, true, true};
    case abi_u32(KHAOZ_GPU_FORMAT_R8_UNORM):
        return {MTL::PixelFormatR8Unorm, 1, false};
    case abi_u32(KHAOZ_GPU_FORMAT_BGRA8_UNORM):
        return {MTL::PixelFormatBGRA8Unorm, 4, false};
    case abi_u32(KHAOZ_GPU_FORMAT_RGBA16_FLOAT):
        return {MTL::PixelFormatRGBA16Float, 8, false};
    case abi_u32(KHAOZ_GPU_FORMAT_RG16_FLOAT):
        return {MTL::PixelFormatRG16Float, 4, false};
    case abi_u32(KHAOZ_GPU_FORMAT_RGBA32_FLOAT):
        return {MTL::PixelFormatRGBA32Float, 16, false};
    default:
        return {};
    }
}

uint32_t mip_extent(uint32_t size, uint32_t level) noexcept { return std::max(1u, size >> level); }

bool valid_sample_count(MTL::Device& adapter, uint32_t count) {
    return std::has_single_bit(count) && count <= 32 && adapter.supportsTextureSampleCount(count);
}

uint32_t sample_count_mask(MTL::Device& adapter) {
    uint32_t result{};
    for (uint32_t count = 1; count <= 32; count *= 2)
        if (adapter.supportsTextureSampleCount(count))
            result |= count;
    return result;
}

uint32_t texture::slices() const noexcept {
    return (desc.usage & cube) != 0 ? desc.array_layers * 6 : desc.array_layers;
}

uint32_t texture::staging_texel_bytes() const noexcept {
    return desc.format == abi_u32(KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT) ? 5u : format.texel_bytes;
}

staging_layout texture::layout(image_plane plane) const noexcept {
    const auto level = [&](uint32_t index) {
        const auto row = uint64_t{mip_extent(desc.width, index)} * staging_texel_bytes();
        return staging_layout{0, row, row * mip_extent(desc.height, index)};
    };
    uint64_t layer_size{};
    uint64_t mip_offset{};
    for (uint32_t index = 0; index < desc.mip_levels; ++index) {
        const auto bytes = level(index).size;
        if (index < plane.mip)
            mip_offset += bytes;
        layer_size += bytes;
    }
    auto result = level(plane.mip);
    result.offset = layer_size * plane.layer + mip_offset;
    return result;
}

texture::texture(MTL::Device& adapter, const khaoz_gpu_texture_desc& request)
    : desc(request), format(pixel_format(desc.format, (desc.usage & depth) != 0)) {
    if (desc.width == 0 || desc.height == 0 || desc.width > texture_extent_limit ||
        desc.height > texture_extent_limit || desc.mip_levels == 0 || desc.array_layers == 0 ||
        desc.mip_levels > static_cast<uint32_t>(std::bit_width(std::max(desc.width, desc.height))) || desc.is_array > 1)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE, "Invalid Metal texture shape");
    if ((desc.usage & ~(staging | depth | color | sampled | mipmapped | cube | storage)) != 0)
        refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "Metal texture usage is unsupported");
    if (format.metal == MTL::PixelFormatInvalid)
        refuse_texture_format(desc);

    if ((desc.usage & staging) != 0) {
        if (desc.usage != staging)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_STAGING, "Staging usage must stand alone");
        const auto layer_bytes = layout({0, 1}).offset;
        if (desc.array_layers > std::numeric_limits<uint32_t>::max() / layer_bytes)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE, "The Metal staging allocation is too large");
        const auto bytes = static_cast<uint32_t>(layer_bytes * desc.array_layers);
        const khaoz_gpu_buffer_desc backing{sizeof(backing), KHAOZ_GPU_DESCRIPTOR_VERSION, bytes,
                                            abi_u32(KHAOZ_GPU_BUFFER_STAGING)};
        readback = std::make_shared<buffer>(adapter, backing, 1);
        return;
    }

    if (((desc.usage & depth) != 0 && !format.depth) || ((desc.usage & color) != 0 && format.depth) ||
        (format.depth && (desc.usage & (mipmapped | storage)) != 0) ||
        (format.metal == MTL::PixelFormatDepth24Unorm_Stencil8 && !adapter.isDepth24Stencil8PixelFormatSupported()))
        refuse_texture_format(desc);
    const bool multisampled = desc.sample_count > 1;
    const bool cubemap = (desc.usage & cube) != 0;
    const bool array = desc.is_array != 0 || desc.array_layers > 1;
    if (!valid_sample_count(adapter, desc.sample_count) ||
        (multisampled && (array || cubemap || desc.mip_levels != 1 || (desc.usage & storage) != 0)) ||
        (cubemap && desc.width != desc.height) || desc.array_layers > 2048)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE, "The Metal texture profile is invalid");

    auto type = MTL::TextureType2D;
    if (cubemap)
        type = desc.array_layers > 1 ? MTL::TextureTypeCubeArray : MTL::TextureTypeCube;
    else if (multisampled)
        type = MTL::TextureType2DMultisample;
    else if (array)
        type = MTL::TextureType2DArray;

    const auto settings = NS::TransferPtr(MTL::TextureDescriptor::alloc()->init());
    settings->setTextureType(type);
    settings->setPixelFormat(format.metal);
    settings->setWidth(desc.width);
    settings->setHeight(desc.height);
    settings->setMipmapLevelCount(desc.mip_levels);
    settings->setArrayLength(desc.array_layers);
    settings->setSampleCount(desc.sample_count);
    settings->setStorageMode(MTL::StorageModePrivate);
    NS::UInteger usage = MTL::TextureUsageUnknown;
    if ((desc.usage & (sampled | storage)) != 0)
        usage |= MTL::TextureUsageShaderRead;
    if ((desc.usage & storage) != 0)
        usage |= MTL::TextureUsageShaderWrite;
    if ((desc.usage & (color | depth)) != 0 || multisampled)
        usage |= MTL::TextureUsageRenderTarget;
    settings->setUsage(static_cast<MTL::TextureUsage>(usage));
    image = NS::TransferPtr(adapter.newTexture(settings.get()));
    if (!image)
        refuse_driver(KHAOZ_ERROR_OUT_OF_MEMORY, KHAOZ_GPU_REASON_DRIVER, "Could not allocate a Private texture", 0,
                      "newTextureWithDescriptor");
}

std::shared_ptr<texture> texture_for(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
    return registry().get<texture>(owner, id, KHAOZ_GPU_KIND_TEXTURE);
}

std::shared_ptr<sampler> make_sampler(MTL::Device& adapter, const khaoz_gpu_sampler_desc& request) {
    const bool point = request.filter == abi_u32(KHAOZ_GPU_FILTER_POINT);
    const bool anisotropic = request.filter == abi_u32(KHAOZ_GPU_FILTER_ANISOTROPIC);
    if (request.filter > abi_u32(KHAOZ_GPU_FILTER_ANISOTROPIC)) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_SAMPLER_FILTER);
        details.invalid_value = request.filter;
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "Unknown Metal sampler filter"};
    }

    const std::array modes{address_mode(request.address_u), address_mode(request.address_v),
                           address_mode(request.address_w)};
    const bool uses_border = std::ranges::find(modes, MTL::SamplerAddressModeClampToBorderColor) != modes.end();
    if (uses_border && !can_sample_border(adapter))
        refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_SAMPLER_ADDRESS,
               "The Metal adapter cannot sample border colors");

    const auto settings = NS::TransferPtr(MTL::SamplerDescriptor::alloc()->init());
    settings->setSAddressMode(modes[0]);
    settings->setTAddressMode(modes[1]);
    settings->setRAddressMode(modes[2]);
    settings->setMinFilter(point ? MTL::SamplerMinMagFilterNearest : MTL::SamplerMinMagFilterLinear);
    settings->setMagFilter(point ? MTL::SamplerMinMagFilterNearest : MTL::SamplerMinMagFilterLinear);
    settings->setMipFilter(point ? MTL::SamplerMipFilterNearest : MTL::SamplerMipFilterLinear);
    settings->setLodMinClamp(0.f);
    settings->setLodMaxClamp(static_cast<float>(std::numeric_limits<uint32_t>::max()));
    if (uses_border)
        settings->setBorderColor(MTL::SamplerBorderColorTransparentBlack);
    settings->setMaxAnisotropy(anisotropic ? std::clamp(request.max_anisotropy, 1u, 16u) : 1u);
    auto state = NS::TransferPtr(adapter.newSamplerState(settings.get()));
    if (!state)
        refuse_driver(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_DRIVER, "Could not create a Metal sampler", 0,
                      "newSamplerStateWithDescriptor");
    return std::make_shared<sampler>(sampler{std::move(state)});
}

} // namespace khaoz::metal
