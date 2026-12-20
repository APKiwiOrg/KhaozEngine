#include "render_pass.hpp"
#include "api.hpp"
#include "legacy.hpp"

#include <algorithm>
#include <unordered_set>

namespace khaoz::metal {
using namespace gpu;
namespace {

struct attachment_refusal {
    khaoz_gpu_handle id{};
    uint32_t index{};
    uint32_t actual{};
    uint32_t required{};
};

[[noreturn]] void refuse_attachment(khaoz_gpu_reason reason, attachment_refusal attachment) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(reason);
    details.subject = attachment.id;
    details.binding = attachment.index;
    details.invalid_value = attachment.actual;
    details.required_usage = attachment.required;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The Metal framebuffer attachment does not match"};
}

std::shared_ptr<texture> attachment(khaoz_gpu_handle owner, khaoz_gpu_handle id, uint32_t index, framebuffer& result,
                                    uint32_t usage) {
    const auto image = texture_for(owner, id);
    if (!image->image || (image->desc.usage & usage) == 0)
        refuse_attachment(KHAOZ_GPU_REASON_FRAMEBUFFER_VIEW,
                          {.id = id, .index = index, .actual = image->desc.usage, .required = usage});
    if (result.width == 0) {
        result.width = image->desc.width;
        result.height = image->desc.height;
        result.samples = image->desc.sample_count;
    }
    if (result.width != image->desc.width || result.height != image->desc.height ||
        result.samples != image->desc.sample_count)
        refuse_attachment(KHAOZ_GPU_REASON_FRAMEBUFFER_SHAPE,
                          {.id = id, .index = index, .actual = image->desc.width, .required = result.width});
    return image;
}

MTL::StoreAction store(bool discard) { return discard ? MTL::StoreActionDontCare : MTL::StoreActionStore; }

} // namespace

render_pass::~render_pass() { close(); }

const framebuffer& render_pass::require_target() const {
    if (!target_)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_FRAMEBUFFER_NOT_BOUND, "No Metal framebuffer is bound");
    return *target_;
}

void render_pass::bind(recording& work, std::shared_ptr<const framebuffer> next,
                       const khaoz_gpu_attachment_store_desc& stores) {
    if (target_ == next && stores.discard_color_mask == stores_.discard_color_mask &&
        stores.discard_depth == stores_.discard_depth && stores.discard_stencil == stores_.discard_stencil)
        return;
    if (has_pending_clears())
        work.compute.close();
    finish(work);
    target_ = std::move(next);
    stores_ = stores;
    scissor_.reset();
}

void render_pass::require_color_index(uint32_t index) const {
    if (index >= require_target().colors.size())
        refuse_attachment(KHAOZ_GPU_REASON_COLOR_ATTACHMENT_INDEX, {.index = index, .actual = index});
}

void render_pass::clear_color(const khaoz_gpu_color_clear_desc& clear) {
    require_color_index(clear.index);
    close();
    colors_[clear.index] = MTL::ClearColor{clear.red, clear.green, clear.blue, clear.alpha};
}

void render_pass::clear_depth(float depth) {
    if (!require_target().depth)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_DEPTH_ATTACHMENT_MISSING,
               "The Metal pass has no depth attachment");
    close();
    depth_ = depth;
}

void render_pass::set_scissor(const khaoz_gpu_scissor_desc& rect) {
    if (rect.index != 0)
        refuse_attachment(KHAOZ_GPU_REASON_SCISSOR_INDEX, {.index = rect.index, .actual = rect.index});
    scissor_ = rect;
}

void render_pass::full_scissor() {
    require_target();
    scissor_.reset();
}

MTL::ScissorRect render_pass::scissor() const noexcept {
    if (!scissor_)
        return {0, 0, target_->width, target_->height};
    const auto x = std::min(scissor_->x, target_->width);
    const auto y = std::min(scissor_->y, target_->height);
    return {x, y, std::min(scissor_->width, target_->width - x), std::min(scissor_->height, target_->height - y)};
}

MTL::RenderCommandEncoder& render_pass::prepare(MTL::CommandBuffer& commands) {
    const auto& target = require_target();
    if (encoder_)
        return *encoder_.get();
    const auto desc = NS::TransferPtr(MTL::RenderPassDescriptor::alloc()->init());
    bool consumes_clears = depth_.has_value();
    for (size_t index = 0; index < target.colors.size(); ++index) {
        auto* color = desc->colorAttachments()->object(index);
        color->setTexture(target.colors[index]->image.get());
        color->setStoreAction(store((stores_.discard_color_mask & (uint64_t{1} << index)) != 0));
        const auto& clear = colors_[index];
        color->setLoadAction(clear ? MTL::LoadActionClear : MTL::LoadActionLoad);
        if (clear) {
            consumes_clears = true;
            color->setClearColor(*clear);
        }
    }
    if (target.depth) {
        const auto load = depth_ ? MTL::LoadActionClear : MTL::LoadActionLoad;
        auto* depth = desc->depthAttachment();
        depth->setTexture(target.depth->image.get());
        depth->setStoreAction(store(stores_.discard_depth != 0));
        depth->setLoadAction(load);
        if (depth_)
            depth->setClearDepth(*depth_);
        if (target.depth->format.stencil) {
            auto* stencil = desc->stencilAttachment();
            stencil->setTexture(target.depth->image.get());
            stencil->setStoreAction(store(stores_.discard_stencil != 0));
            stencil->setLoadAction(load);
            if (depth_)
                stencil->setClearStencil(0);
        }
    }
    encoder_ = NS::RetainPtr(commands.renderCommandEncoder(desc.get()));
    if (!encoder_)
        refuse_driver(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_DRIVER, "Could not open a Metal render encoder", 0,
                      "renderCommandEncoderWithDescriptor");
    if (consumes_clears)
        ++consumed_clear_batches_;
    colors_.fill(std::nullopt);
    depth_.reset();
    ++epoch_;
    encoder_->setViewport({0., 0., double(target.width), double(target.height), 0., 1.});
    return *encoder_.get();
}

bool render_pass::has_pending_color_clear_for(const texture& target) const noexcept {
    if (!target_)
        return false;
    for (std::size_t i = 0; i < target_->colors.size(); ++i)
        if (target_->colors[i].get() == &target && colors_[i])
            return true;
    return false;
}

bool render_pass::has_pending_clears() const noexcept {
    return depth_ || std::ranges::any_of(colors_, [](const auto& clear) { return clear.has_value(); });
}

khaoz_gpu_attachment_clear_state render_pass::attachment_clear_state() const noexcept {
    uint64_t pending_colors = 0;
    for (size_t index = 0; index < colors_.size(); ++index)
        if (colors_[index])
            pending_colors |= uint64_t{1} << index;
    return {sizeof(khaoz_gpu_attachment_clear_state),
            KHAOZ_GPU_DESCRIPTOR_VERSION,
            consumed_clear_batches_,
            pending_colors,
            depth_ ? 1u : 0u,
            0u};
}

void render_pass::finish(recording& work) {
    if (has_pending_clears())
        prepare(work.buffer());
    close();
}

void render_pass::close() noexcept {
    if (encoder_) {
        encoder_->endEncoding();
        encoder_.reset();
    }
}

} // namespace khaoz::metal

using namespace khaoz::gpu;
using namespace khaoz::metal;

khaoz_gpu_framebuffer_info khaoz::metal::device::describe_framebuffer(framebuffer_query query) {
    const device_activity::lease active(activity_);
    require_call(query.owner);
    if (!active)
        refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The Metal device is closing", query.owner);
    const auto target = registry().get<const framebuffer>(query.owner, query.framebuffer, KHAOZ_GPU_KIND_FRAMEBUFFER);
    khaoz_gpu_framebuffer_info info{};
    info.size = sizeof(info);
    info.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    info.color_count = static_cast<uint32_t>(target->color_count());
    for (uint32_t index = 0; index < info.color_count; ++index)
        info.color_formats[index] = target->color_format(index);
    info.depth_format = target->depth_format();
    info.sample_count = target->samples;
    return info;
}

khaoz_status khaoz::metal::legacy::framebuffer_create(khaoz_gpu_handle owner, const khaoz_gpu_framebuffer_desc* input,
                                                      khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal) {
    clear_if_present(id);
    return with_device(owner, refusal, [&](auto&) {
        auto& result = output(id);
        const auto& desc = descriptor(input);
        require_data(desc.colors, desc.color_count);
        if (desc.color_count == 0 && desc.depth == 0)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_FRAMEBUFFER_EMPTY,
                   "A Metal framebuffer needs attachments");
        if (desc.color_count > color_attachment_limit) {
            khaoz_gpu_refusal details{};
            details.reason = abi_u32(KHAOZ_GPU_REASON_FRAMEBUFFER_COLOR_COUNT);
            details.invalid_value = desc.color_count;
            details.limit = color_attachment_limit;
            throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The Metal framebuffer has too many colors"};
        }
        auto target = std::make_shared<framebuffer>();
        std::unordered_set<khaoz_gpu_handle> used;
        for (uint32_t index = 0; index < desc.color_count; ++index) {
            const auto token = desc.colors[index];
            if (!used.insert(token).second)
                refuse_attachment(KHAOZ_GPU_REASON_FRAMEBUFFER_DUPLICATE_ATTACHMENT, {.id = token, .index = index});
            target->colors.push_back(
                attachment(owner, token, index, *target, abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET)));
        }
        if (desc.depth != 0)
            target->depth =
                attachment(owner, desc.depth, UINT32_MAX, *target, abi_u32(KHAOZ_GPU_TEXTURE_DEPTH_STENCIL));
        result = registry().add(owner, KHAOZ_GPU_KIND_FRAMEBUFFER, target);
    });
}
