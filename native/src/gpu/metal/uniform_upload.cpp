#include "uniform_upload.hpp"
#include "device.hpp"

#include <array>

namespace khaoz::metal {
namespace {

// Metal blits require four-byte offsets and lengths.
constexpr auto copy_source = R"(
#include <metal_stdlib>
using namespace metal;
kernel void copy_uniform_bytes(const device uchar* source [[buffer(0)]],
                               device uchar* target [[buffer(1)]],
                               constant uint2& offsets [[buffer(2)]],
                               uint index [[thread_position_in_grid]]) {
    target[offsets.y + index] = source[offsets.x + index];
}
)";

NS::SharedPtr<MTL::ComputePipelineState> compile_pipeline(MTL::Device& adapter) {
    NS::Error* error{};
    const auto library =
        NS::TransferPtr(adapter.newLibrary(NS::String::string(copy_source, NS::UTF8StringEncoding), nullptr, &error));
    if (!library)
        gpu::refuse_driver(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_DRIVER,
                           "Could not compile the Metal byte-copy library",
                           error == nullptr ? 0 : static_cast<int32_t>(error->code()), "newLibrary");

    const auto function =
        NS::TransferPtr(library->newFunction(NS::String::string("copy_uniform_bytes", NS::UTF8StringEncoding)));
    if (!function)
        gpu::refuse_driver(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_DRIVER, "Could not find the Metal byte-copy kernel",
                           0, "newFunction");
    error = nullptr;
    auto pipeline = NS::TransferPtr(adapter.newComputePipelineState(function.get(), &error));
    if (!pipeline)
        gpu::refuse_driver(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_DRIVER,
                           "Could not create the Metal byte-copy pipeline",
                           error == nullptr ? 0 : static_cast<int32_t>(error->code()), "newComputePipelineState");
    return pipeline;
}

} // namespace

MTL::ComputePipelineState& uniform_upload::pipeline_for(MTL::Device& adapter) {
    auto* cached = pipeline_.load();
    if (cached != nullptr)
        return *cached;

    auto compiled = compile_pipeline(adapter);
    auto* next = compiled.get();
    if (!pipeline_.compare_exchange_strong(cached, next))
        return *cached;
    compiled.detach();
    return *next;
}

void uniform_upload::encode(device& owner, recording& work, MTL::Buffer& source, uint64_t source_offset,
                            const buffer_use& target) {
    auto& pipeline = pipeline_for(owner.adapter());
    owner.route().require_live();
    const auto encoder = NS::RetainPtr(work.buffer().computeCommandEncoder());
    if (!encoder)
        gpu::refuse_driver(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_DRIVER, "Could not open the Metal byte-copy encoder",
                           0, "computeCommandEncoder");
    const std::array offsets{static_cast<uint32_t>(source_offset), static_cast<uint32_t>(target.window.offset)};
    encoder->setComputePipelineState(&pipeline);
    encoder->setBuffer(&source, 0, 0);
    encoder->setBuffer(target.target->storage.get(), 0, 1);
    encoder->setBytes(offsets.data(), sizeof(offsets), 2);
    encoder->dispatchThreads(MTL::Size(target.window.length, 1, 1), MTL::Size(pipeline.threadExecutionWidth(), 1, 1));
    encoder->endEncoding();
    work.encoded = true;
}

void uniform_upload::reset() noexcept {
    if (auto* pipeline = pipeline_.exchange(nullptr)) {
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        pipeline->release();
    }
}

} // namespace khaoz::metal
