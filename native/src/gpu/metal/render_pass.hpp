#pragma once

#include "image.hpp"
#include <vector>

namespace khaoz::metal {

struct recording;

struct framebuffer {
    std::vector<std::shared_ptr<texture>> colors;
    std::shared_ptr<texture> depth;
    uint32_t width{};
    uint32_t height{};
    uint32_t samples{};
    bool presentation_metadata{};

    size_t color_count() const noexcept { return colors.size(); }
    uint32_t color_format(size_t index) const noexcept { return colors[index]->desc.format; }
    uint32_t depth_format() const noexcept { return depth ? depth->desc.format : UINT32_MAX; }
};

class render_pass {
  public:
    ~render_pass();
    const framebuffer& require_target() const;
    void bind(recording& work, std::shared_ptr<const framebuffer> next, const khaoz_gpu_attachment_store_desc& stores);
    bool needs_drawable() const noexcept { return target_ && target_->presentation_metadata; }
    void attach_drawable(std::shared_ptr<const framebuffer> target) noexcept { target_ = std::move(target); }
    void require_color_index(uint32_t index) const;
    void clear_color(const khaoz_gpu_color_clear_desc& clear);
    void clear_depth(float depth);
    void set_scissor(const khaoz_gpu_scissor_desc& rect);
    void full_scissor();
    MTL::ScissorRect scissor() const noexcept;
    MTL::RenderCommandEncoder& prepare(MTL::CommandBuffer& commands);
    bool has_pending_color_clear_for(const texture& target) const noexcept;
    khaoz_gpu_attachment_clear_state attachment_clear_state() const noexcept;
    void finish(recording& work);
    bool open() const noexcept { return bool(encoder_); }
    uint64_t epoch() const noexcept { return epoch_; }
    void close() noexcept;

  private:
    bool has_pending_clears() const noexcept;

    std::shared_ptr<const framebuffer> target_;
    khaoz_gpu_attachment_store_desc stores_{};
    std::array<std::optional<MTL::ClearColor>, color_attachment_limit> colors_{};
    std::optional<float> depth_;
    std::optional<khaoz_gpu_scissor_desc> scissor_;
    NS::SharedPtr<MTL::RenderCommandEncoder> encoder_;
    uint64_t epoch_{};
    uint64_t consumed_clear_batches_{};
};

} // namespace khaoz::metal
