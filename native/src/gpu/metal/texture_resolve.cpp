#include "api.hpp"

namespace khaoz::metal {
using namespace gpu;
namespace {

resolve_texture resolve_info(const texture& image) {
    const auto& desc = image.desc;
    return {desc.width, desc.height, desc.format, desc.usage, desc.sample_count};
}

} // namespace

resolve_textures device::inspect_resolve(resolve_recording recording, const khaoz_gpu_texture_resolve_desc& request) {
    const device_activity::lease active(activity());
    require_call(recording.owner);
    if (!active)
        refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The Metal device is closing", recording.owner);
    const auto source = texture_for(recording.owner, request.source);
    const auto destination = texture_for(recording.owner, request.destination);
    const auto list = list_for(recording.owner, recording.commands);
    return {resolve_info(*source), resolve_info(*destination), list->work && !list->work->sealed};
}

void device::resolve(resolve_recording recording, const khaoz_gpu_texture_resolve_desc& request) {
    const device_activity::lease active(activity());
    require_call(recording.owner);
    if (!active)
        refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The Metal device is closing", recording.owner);
    const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    const auto source = texture_for(recording.owner, request.source);
    const auto destination = texture_for(recording.owner, request.destination);
    const auto list = list_for(recording.owner, recording.commands);
    auto& work = require_live_recording(*this, *list, recording.commands);
    work.finish();

    const auto desc = NS::TransferPtr(MTL::RenderPassDescriptor::alloc()->init());
    auto* color = desc->colorAttachments()->object(0);
    color->setTexture(source->image.get());
    color->setResolveTexture(destination->image.get());
    color->setLoadAction(MTL::LoadActionLoad);
    color->setStoreAction(request.preserve_source != 0 ? MTL::StoreActionStoreAndMultisampleResolve
                                                       : MTL::StoreActionMultisampleResolve);
    const auto encoder = NS::RetainPtr(work.buffer().renderCommandEncoder(desc.get()));
    if (!encoder)
        refuse(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_DRIVER, "Could not open the Metal resolve encoder");
    encoder->endEncoding();
}

} // namespace khaoz::metal
