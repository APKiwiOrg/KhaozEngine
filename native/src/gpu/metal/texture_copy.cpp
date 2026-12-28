#include "api.hpp"
#include "legacy.hpp"

#include <algorithm>

namespace khaoz::metal {
using namespace gpu;
namespace {

struct copy_side {
    khaoz_gpu_handle id;
    const texture& image;
    image_plane plane;

    auto layout() const noexcept { return image.layout(plane); }
};

[[noreturn]] void refuse_copy_shape(const copy_side& source, const copy_side& destination) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_RANGE);
    details.subject = destination.id;
    details.expected_owner = source.id;
    details.invalid_value = source.image.desc.format;
    details.required_usage = destination.image.desc.format;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The Metal copy requires compatible texture shapes"};
}

void require_whole_shape(const copy_side& source, const copy_side& destination) {
    const auto& src = source.image.desc;
    const auto& dst = destination.image.desc;
    if (src.width != dst.width || src.height != dst.height || src.mip_levels != dst.mip_levels ||
        source.image.slices() != destination.image.slices() || src.format != dst.format)
        refuse_copy_shape(source, destination);
}

void require_swapchain_shape(const texture& source, const copy_side& destination) {
    const auto& src = source.desc;
    const auto& dst = destination.image.desc;
    if (src.width == dst.width && src.height == dst.height && src.format == dst.format && dst.mip_levels == 1 &&
        dst.sample_count == 1)
        return;
    khaoz_gpu_refusal details{};
    details.reason = KHAOZ_GPU_REASON_SWAPCHAIN_COPY_SHAPE;
    details.subject = destination.id;
    details.limit = src.width;
    details.invalid_value = src.height;
    details.actual_kind = src.format;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The destination must match the Metal drawable"};
}

void require_copy_region(const copy_side& side, const MTL::Size& extent) {
    const auto& image = side.image;
    if (side.plane.mip >= image.desc.mip_levels || side.plane.layer >= image.slices() ||
        extent.width > mip_extent(image.desc.width, side.plane.mip) ||
        extent.height > mip_extent(image.desc.height, side.plane.mip))
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE, "The Metal texture copy exceeds the subresource",
               side.id);
}

bool depth_readback(const texture& source, const texture& destination) noexcept {
    return source.image && source.format.metal == MTL::PixelFormatDepth32Float_Stencil8 &&
           destination.readback && destination.desc.format == abi_u32(KHAOZ_GPU_FORMAT_R32_FLOAT);
}

void require_copy_compatibility(const copy_side& source, const copy_side& destination) {
    const auto& src = source.image;
    const auto& dst = destination.image;
    if (source.id == destination.id && source.plane.mip == destination.plane.mip &&
        source.plane.layer == destination.plane.layer)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_OVERLAP, "The Metal texture copy overlaps", source.id);
    if ((src.image && src.desc.sample_count != 1) || (dst.image && dst.desc.sample_count != 1))
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_MULTISAMPLED_TRANSFER_IMAGE,
               "A Metal texture copy requires single-sample images", destination.id);
    if ((src.readback && dst.readback) || depth_readback(src, dst))
        return;
    if (src.format.stencil && dst.readback)
        refuse_texture_format(src.desc, source.id);
    if (dst.format.stencil && src.readback)
        refuse_texture_format(dst.desc, destination.id);
    if (src.staging_texel_bytes() != dst.staging_texel_bytes() ||
        (src.image && dst.image && src.format.metal != dst.format.metal))
        refuse_copy_shape(source, destination);
}

void note_staging_use(std::vector<buffer_use>& uses, const copy_side& side, const MTL::Size& extent,
                      bool whole_subresource) {
    if (!side.image.readback)
        return;
    const auto layout = side.layout();
    const byte_range window = whole_subresource
                                  ? byte_range{layout.offset, layout.size}
                                  : byte_range{layout.offset, extent.width * side.image.staging_texel_bytes(),
                                               layout.row_pitch, static_cast<uint32_t>(extent.height)};
    uses.push_back({side.id, side.image.readback, window});
}

void encode_copy(MTL::BlitCommandEncoder& encoder, const copy_side& source, const copy_side& destination,
                 const MTL::Size& extent) {
    const auto& from = source.image;
    const auto& to = destination.image;
    const auto a = source.plane;
    const auto b = destination.plane;
    const MTL::Origin origin{0, 0, 0};
    if (from.image && to.image) {
        encoder.copyFromTexture(from.image.get(), a.layer, a.mip, origin, extent, to.image.get(), b.layer, b.mip,
                                origin);
    } else if (depth_readback(from, to)) {
        const auto layout = destination.layout();
        encoder.copyFromTexture(from.image.get(), a.layer, a.mip, origin, extent, to.readback->storage.get(),
                                layout.offset, layout.row_pitch, layout.size, MTL::BlitOptionDepthFromDepthStencil);
    } else if (from.image) {
        const auto layout = destination.layout();
        encoder.copyFromTexture(from.image.get(), a.layer, a.mip, origin, extent, to.readback->storage.get(),
                                layout.offset, layout.row_pitch, layout.size);
    } else if (to.image) {
        const auto layout = source.layout();
        encoder.copyFromBuffer(from.readback->storage.get(), layout.offset, layout.row_pitch, 0, extent, to.image.get(),
                               b.layer, b.mip, origin);
    } else {
        const auto read = source.layout();
        const auto write = destination.layout();
        encoder.copyFromBuffer(from.readback->storage.get(), read.offset, to.readback->storage.get(), write.offset,
                               std::min(read.size, write.size));
    }
}

void require_staging_alignment(const copy_side& source, const copy_side& destination) {
    if (!source.image.readback || !destination.image.readback)
        return;
    for (const auto* side : {&source, &destination}) {
        const auto layout = side->layout();
        if (layout.offset % 4 == 0)
            continue;
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_ALIGNMENT);
        details.subject = side->id;
        details.binding = static_cast<uint32_t>(layout.offset);
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The Metal staging offset is unaligned"};
    }
}

struct copy_job {
    copy_side source;
    copy_side destination;
    MTL::Size extent;
};

void record_copies(device& adapter, recording& work, std::span<const copy_job> jobs) {
    std::vector<buffer_use> uses;
    for (const auto& job : jobs) {
        require_copy_region(job.source, job.extent);
        require_copy_region(job.destination, job.extent);
        require_copy_compatibility(job.source, job.destination);
        require_staging_alignment(job.source, job.destination);
        const bool staging_pair = job.source.image.readback && job.destination.image.readback;
        note_staging_use(uses, job.source, job.extent, staging_pair);
        note_staging_use(uses, job.destination, job.extent, staging_pair);
    }
    {
        const std::lock_guard lock(adapter.state());
        for (const auto& use : uses)
            require_gpu_access(use);
    }

    work.reserve_uses(uses.size());
    work.finish();
    auto encoder = work.open_blit();
    for (const auto& job : jobs)
        encode_copy(*encoder.get(), job.source, job.destination, job.extent);
    encoder->endEncoding();
    work.uses.insert(work.uses.end(), uses.begin(), uses.end());
}

} // namespace

// The ABI fixes the order and kinds of the opaque handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status legacy::commands_copy_swapchain_color(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                   khaoz_gpu_handle destination, khaoz_gpu_refusal* refusal) {
    return with_work(owner, refusal, [&](auto& adapter) {
        if (adapter.route().lost())
            static_cast<void>(require_live_recording(adapter, *list_for(owner, commands), commands));
        const auto frame = adapter.copyable_frame(owner);
        const auto& source = *frame.target->colors.front();
        const auto list = list_for(owner, commands);
        const auto target = texture_for(owner, destination);
        const copy_side to{destination, *target, {}};
        require_swapchain_shape(source, to);
        auto& work = list->require_recording(commands);
        frame.require_binding(work);
        const copy_job job{{0, source, {}}, to, {source.desc.width, source.desc.height, 1}};
        record_copies(adapter, work, std::span(&job, 1));
        frame.retain_for_submit(work);
    });
}

// The C ABI fixes the order of opaque handles and the copy descriptor.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status legacy::commands_copy_texture(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                           khaoz_gpu_handle source_id, khaoz_gpu_handle target_id,
                                           const khaoz_gpu_texture_copy_desc* region, khaoz_gpu_refusal* refusal) {
    return with_work(owner, refusal, [&](auto& adapter) {
        const auto list = list_for(owner, commands);
        auto& work = require_live_recording(adapter, *list, commands);
        const auto source = texture_for(owner, source_id);
        const auto target = texture_for(owner, target_id);
        if (region != nullptr) {
            const auto& copy = descriptor(region);
            if (copy.width == 0 || copy.height == 0)
                return;
            const copy_job job{{source_id, *source, {copy.source_mip, copy.source_layer}},
                               {target_id, *target, {copy.target_mip, copy.target_layer}},
                               {copy.width, copy.height, 1}};
            record_copies(adapter, work, std::span(&job, 1));
            return;
        }

        require_whole_shape({source_id, *source, {}}, {target_id, *target, {}});
        const auto& desc = source->desc;
        std::vector<copy_job> jobs;
        jobs.reserve(uint64_t{source->slices()} * desc.mip_levels);
        for (uint32_t layer = 0; layer < source->slices(); ++layer) {
            for (uint32_t mip = 0; mip < desc.mip_levels; ++mip) {
                const image_plane plane{mip, layer};
                jobs.push_back({{source_id, *source, plane},
                                {target_id, *target, plane},
                                {mip_extent(desc.width, mip), mip_extent(desc.height, mip), 1}});
            }
        }
        record_copies(adapter, work, jobs);
    });
}

} // namespace khaoz::metal
