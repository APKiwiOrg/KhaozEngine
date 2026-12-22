#include "post_filter_images.hpp"

#include <algorithm>
#include <cstring>

namespace khaoz::render {

void post_route::add(post_filter filter) noexcept {
    const auto destination = source_ == frame_target::ping_a ? frame_target::ping_b : frame_target::ping_a;
    hops_[count_++] = {filter, source_, destination};
    source_ = destination;
}

bool post_route::runs(post_filter filter) const noexcept {
    return std::ranges::find(hops(), filter, &post_hop::filter) != hops().end();
}

void post_route::prepare(const khaoz_render_post_settings& post, const khaoz_render_quality_settings& quality,
                         bool distortion, const khaoz_render_temporal_resolve_settings* resolve) noexcept {
    count_ = 0;
    source_ = frame_target::color;
    const bool outline = (post.flags & KHAOZ_RENDER_POST_OUTLINE) != 0;
    const bool sharpen = resolve != nullptr && resolve->sharpness > 0.0F;
    outlines_before_resolve_ = outline && resolve != nullptr;
    const bool hdr = (post.flags & KHAOZ_RENDER_POST_HDR) != 0;
    const bool bloom = (post.flags & KHAOZ_RENDER_POST_BLOOM) != 0;
    if (distortion)
        add(post_filter::distortion);
    if (hdr) {
        if (bloom)
            add(post_filter::bloom);
        add(post_filter::tone);
    }
    if (sharpen)
        add(post_filter::sharpen);
    if ((post.flags & KHAOZ_RENDER_POST_QUANTIZE) != 0)
        add(post_filter::palette);
    edge_flips_mrt_ = count_ % 2 != 0;
    if (outline && resolve == nullptr)
        add(post_filter::edge);
    if (!hdr && bloom)
        add(post_filter::bloom);
    if ((quality.flags & KHAOZ_RENDER_QUALITY_FXAA) != 0)
        add(post_filter::fxaa);
}

void bloom_filter_images::pack(uint32_t width, uint32_t height, const khaoz_render_post_settings& post) noexcept {
    bright = {post.bloom_threshold, post.bloom_knee <= 0.0F ? 0.0F : post.bloom_knee, 0.0F, 0.0F};
    composite = {post.bloom_intensity, 0.0F, 0.0F, 0.0F};
    constexpr auto max_radius = KHAOZ_RENDER_BLOOM_WEIGHT_COUNT - 1u;
    const auto radius = std::min(post.bloom_radius, max_radius);
    const float x = 1.0F / static_cast<float>(bloom_extent(width));
    const float y = 1.0F / static_cast<float>(bloom_extent(height));
    horizontal = {x, y, 0.0F, 0.0F, static_cast<float>(radius), 1.0F};
    for (std::size_t i = 0; i <= radius; ++i)
        horizontal[8 + i * 4] = post.bloom_weights[i];
    vertical = horizontal;
    vertical[5] = 0.0F;
    vertical[6] = 1.0F;
}

void post_filter_images::pack(const khaoz_render_frame_view& view, const khaoz_render_post_settings& post,
                              const khaoz_render_quality_settings& quality, std::span<const std::byte> colors,
                              bool distortion, const khaoz_render_temporal_resolve_settings* resolve) noexcept {
    route.prepare(post, quality, distortion, resolve);
    // The history and the chain images of a resolving view are display size, never smaller than one texel.
    const auto width =
        static_cast<uint32_t>(resolve != nullptr ? std::max(1, view.display_width) : view.internal_width);
    const auto height =
        static_cast<uint32_t>(resolve != nullptr ? std::max(1, view.display_height) : view.internal_height);
    const std::array<float, 4> texel{1.0F / static_cast<float>(width), 1.0F / static_cast<float>(height)};
    for (const auto& hop : route.hops()) {
        switch (hop.filter) {
        case post_filter::bloom:
            bloom.pack(width, height, post);
            break;
        case post_filter::palette: {
            palette.fill(0.0F);
            if (!colors.empty())
                std::memcpy(palette.data(), colors.data(), colors.size());
            const auto color_count = colors.size() / sizeof(khaoz_render_palette_entry);
            palette[palette.size() - 4] = static_cast<float>(color_count);
            palette[palette.size() - 3] = (post.flags & KHAOZ_RENDER_POST_DITHER) != 0 ? 1.0F : 0.0F;
            break;
        }
        case post_filter::fxaa:
            fxaa = texel;
            break;
        case post_filter::sharpen:
            sharpen = {texel[0], texel[1], resolve != nullptr ? resolve->sharpness : 0.0F, 0.0F};
            break;
        default:
            break;
        }
    }
}

bool post_filter_images::image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept {
    post_filter owner{};
    switch (kind) {
    case KHAOZ_RENDER_IMAGE_BLOOM_BRIGHT:
        owner = post_filter::bloom;
        bytes = std::as_bytes(std::span{bloom.bright});
        break;
    case KHAOZ_RENDER_IMAGE_BLOOM_HORIZONTAL:
        owner = post_filter::bloom;
        bytes = std::as_bytes(std::span{bloom.horizontal});
        break;
    case KHAOZ_RENDER_IMAGE_BLOOM_VERTICAL:
        owner = post_filter::bloom;
        bytes = std::as_bytes(std::span{bloom.vertical});
        break;
    case KHAOZ_RENDER_IMAGE_BLOOM_COMPOSITE:
        owner = post_filter::bloom;
        bytes = std::as_bytes(std::span{bloom.composite});
        break;
    case KHAOZ_RENDER_IMAGE_PALETTE:
        owner = post_filter::palette;
        bytes = std::as_bytes(std::span{palette});
        break;
    case KHAOZ_RENDER_IMAGE_FXAA:
        owner = post_filter::fxaa;
        bytes = std::as_bytes(std::span{fxaa});
        break;
    case KHAOZ_RENDER_IMAGE_SHARPEN:
        owner = post_filter::sharpen;
        bytes = std::as_bytes(std::span{sharpen});
        break;
    default:
        return false;
    }

    if (!route.runs(owner))
        bytes = {};
    return true;
}

} // namespace khaoz::render
