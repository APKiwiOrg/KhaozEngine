#include "render/frame_packet.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::render {
namespace {

using matrix = std::array<float, 16>;

constexpr matrix identity{1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1};
constexpr matrix view_now{0.8F, 0.1F, -0.6F, 0, 0, 0.98F, 0.2F, 0, 0.6F, -0.15F, 0.8F, 0, -1.5F, -2.25F, 4.0F, 1.0F};
constexpr matrix view_then{0.6F, 0.12F, -0.8F, 0, 0, 0.97F, 0.25F, 0, 0.8F, -0.2F, 0.6F, 0, -1.25F, -2.5F, 4.5F, 1.0F};
constexpr matrix perspective{1.5F,         0, 0, 0, 0, 2.0F, 0, 0, 0.0625F, -0.125F, -1.00390625F, -1.0F, 0, 0,
                             -0.25390625F, 0};
constexpr matrix wide{1.25F, 0, 0, 0, 0, 2.0F, 0, 0, 0.0625F, -0.125F, -1.00390625F, -1.0F, 0, 0, -0.25390625F, 0};
constexpr matrix orthographic{0.25F, 0, 0, 0, 0, 0.3F, 0, 0, 0, 0, -0.01F, 0, 0.1F, -0.2F, -0.001F, 1.0F};
constexpr matrix singular{0, 0, 0, 0, 0, 2.0F, 0, 0, 0.0625F, -0.125F, -1.00390625F, -1.0F, 0, 0, -0.25390625F, 0};

// The words TemporalResolveMath.BuildUniforms and BuildDepthStore write for the same view pairs.
struct managed_block {
    std::string_view name;
    matrix projection;
    matrix previous_projection;
    uint32_t background;
    bool readable;
    std::array<uint32_t, 16> current_to_previous;
    std::array<uint32_t, 16> background_to_previous;
    std::array<uint32_t, 4> depth;
};

constexpr std::array managed_blocks{
    managed_block{"perspective",
                  perspective,
                  wide,
                  KHAOZ_RENDER_BACKGROUND_SOLID,
                  true,
                  {0x3f23bef5, 0xbc18dfd5, 0xbe3ec1c7, 0x00000000, 0xbce1c386, 0x3f000ce7, 0x3ce9d3a6, 0x00000000,
                   0xbe6818b9, 0xbc3726a8, 0xbf7c48d6, 0x00000000, 0xbf81f0ad, 0xbd7f8e7d, 0x3ea809ad, 0x3f800000},
                  {0x3f49b3ac, 0x3b9787c6, 0x3e3f8089, 0x3e3ec1c7, 0xbd05cb96, 0x3f7f2ffa, 0xbceabd7a, 0xbce9d3a6,
                   0x00000000, 0x00000000, 0x3f800000, 0x00000000, 0xbeb0988e, 0x3dce7f2c, 0xbc6eb84a, 0x3f7c48d6},
                  {0x3f800000, 0x3e817e81, 0x42820000, 0x00000000}},
    managed_block{"orthographic",
                  orthographic,
                  orthographic,
                  KHAOZ_RENDER_BACKGROUND_STARFIELD,
                  true,
                  {0x40759e70, 0xbd654fc0, 0xbf8f1155, 0x00000000, 0xbe3c22ef, 0x40556ad5, 0x3e42db0a, 0x00000000,
                   0xbe8a47c2, 0x3d54b3a3, 0xbf7863fb, 0x00000000, 0xbfb7c470, 0x3f1c31dc, 0x3ef4c01d, 0x3f800000},
                  {0x3f759e70, 0xbc899640, 0x3c37206d, 0x00000000, 0xbd3c22ef, 0x3f800ce7, 0xbaf96a4a, 0x00000000,
                   0xc0d8101f, 0x3fc76869, 0x3f7863fb, 0x00000000, 0xbc42b1c3, 0x3b5953a8, 0xbac847c9, 0x3f800000},
                  {0x00000000, 0x3dccccce, 0x42c83334, 0x00000000}},
    managed_block{"singular",
                  singular,
                  perspective,
                  KHAOZ_RENDER_BACKGROUND_SOLID,
                  false,
                  {0x3f800000, 0x00000000, 0x00000000, 0x00000000, 0x00000000, 0x3f800000, 0x00000000, 0x00000000,
                   0x00000000, 0x00000000, 0x3f800000, 0x00000000, 0x00000000, 0x00000000, 0x00000000, 0x3f800000},
                  {0x3f800000, 0x00000000, 0x00000000, 0x00000000, 0x00000000, 0x3f800000, 0x00000000, 0x00000000,
                   0x00000000, 0x00000000, 0x3f800000, 0x00000000, 0x00000000, 0x00000000, 0x00000000, 0x3f800000},
                  {0x3f800000, 0x3e817e81, 0x42820000, 0x00000000}},
};

template <std::size_t Count> std::array<uint32_t, Count> words(std::span<const float, Count> values) {
    std::array<uint32_t, Count> result{};
    std::ranges::transform(values, result.begin(), [](float value) { return std::bit_cast<uint32_t>(value); });
    return result;
}

template <std::size_t Offset, std::size_t Count> auto lanes(const std::array<float, 64>& block) {
    return words(std::span{block}.template subspan<Offset, Count>());
}

struct resolving_view {
    frame_packet packet;
    temporal_latch last;

    resolving_view() {
        packet.view.frame_index = 1;
        packet.view.internal_width = 85;
        packet.view.internal_height = 47;
        packet.view.display_width = 128;
        packet.view.display_height = 96;
        packet.quality.flags = KHAOZ_RENDER_QUALITY_MOTION | KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE;
        packet.temporal.cut_distance = 10.0F;
        packet.temporal.display_over_internal = 1.5F;
        packet.temporal_resolve.entry = KHAOZ_RENDER_TEMPORAL_ENTRY_SPLIT;
        packet.temporal_resolve.camera_travel = 0.75F;
        last.view = packet.view;
        last.view.frame_index = 0;
        last.quality = packet.quality;
        last.settings = packet.temporal;
        last.resolves = true;
        last.diagnostics.active = 1;
    }

    prepared_frame pack() const {
        prepared_frame frame;
        packet.pack(frame, KHAOZ_GPU_BACKEND_VULKAN, {}, {}, &last);
        return frame;
    }
};

std::vector<post_filter> filters(const prepared_frame& frame) {
    std::vector<post_filter> result;
    for (const auto& hop : frame.images.filters.route.hops())
        result.push_back(hop.filter);
    return result;
}

} // namespace

TEST_SUITE("RenderPackers") {
    TEST_CASE("TheResolveBlockMatchesManagedWithAndWithoutReadableHistory") {
        for (const auto& block : managed_blocks) {
            const std::string name{block.name};
            CAPTURE(name);
            resolving_view source;
            std::ranges::copy(view_now, source.packet.view.view);
            std::ranges::copy(block.projection, source.packet.view.projection);
            std::ranges::copy(view_then, source.last.view.view);
            std::ranges::copy(block.previous_projection, source.last.view.projection);
            source.packet.post.background = block.background;
            const auto frame = source.pack();
            const auto& images = frame.images.temporal_resolve;
            REQUIRE(frame.temporal.primary.diagnostics.history_valid == 1);
            CHECK(images.readable() == block.readable);
            CHECK(images.upscales());

            const auto star = block.background == KHAOZ_RENDER_BACKGROUND_STARFIELD ? 1.0F : 0.0F;
            const std::array<float, 8> sizes{85,
                                             47,
                                             128,
                                             96,
                                             frame.view.jitter_pixels[0],
                                             frame.view.jitter_pixels[1],
                                             96.0F / 47.0F,
                                             block.readable ? 1.0F : 0.0F};
            const std::array<float, 4> parameters{0, star, block.readable ? 0.75F : 0.0F, 0};
            const auto previous = block.readable ? block.previous_projection : block.projection;
            CHECK(lanes<0, 16>(images.resolve) == block.current_to_previous);
            CHECK(lanes<16, 16>(images.resolve) == block.background_to_previous);
            CHECK(lanes<32, 16>(images.resolve) == words(std::span{previous}));
            CHECK(lanes<48, 8>(images.resolve) == words(std::span{sizes}));
            CHECK(lanes<56, 4>(images.resolve) == block.depth);
            CHECK(lanes<60, 4>(images.resolve) == words(std::span{parameters}));
            CHECK(words(std::span{images.depth_store}) == block.depth);

            const visibility_read stored{{0.25F, -0.375F}, true, true};
            const auto kept = recorded_uniforms(images, true, stored);
            CHECK(kept.resolve == images.resolve);
            CHECK(kept.readable == block.readable);
            CHECK(kept.visibility == std::array{0.25F, -0.375F, block.readable ? 1.0F : 0.0F, 0.0F});

            const auto dropped = recorded_uniforms(images, false, {stored.jitter, false, false});
            CHECK(lanes<0, 16>(dropped.resolve) == words(std::span{identity}));
            CHECK(lanes<16, 16>(dropped.resolve) == words(std::span{identity}));
            CHECK(lanes<32, 16>(dropped.resolve) == words(std::span{block.projection}));
            CHECK(lanes<48, 7>(dropped.resolve) == lanes<48, 7>(images.resolve));
            CHECK(dropped.resolve[55] == 0.0F);
            CHECK(lanes<56, 4>(dropped.resolve) == block.depth);
            CHECK(dropped.resolve[61] == star);
            CHECK(dropped.resolve[62] == 0.0F);
            CHECK(dropped.visibility == std::array{0.25F, -0.375F, 0.0F, 0.0F});
        }
    }

    TEST_CASE("TheResolvingChainRunsAtDisplaySizeAndSharpensWhereManagedDoes") {
        using enum post_filter;
        resolving_view source;
        auto& packet = source.packet;
        std::ranges::copy(perspective, packet.view.projection);
        packet.temporal_resolve.sharpness = 0.5F;
        const khaoz_render_distortion_sprite sprite{};
        packet.distortion_sprites = std::as_bytes(std::span{&sprite, 1});
        packet.post.flags = KHAOZ_RENDER_POST_HDR;
        for (const auto flag : {KHAOZ_RENDER_POST_BLOOM, KHAOZ_RENDER_POST_QUANTIZE, KHAOZ_RENDER_POST_OUTLINE})
            packet.post.flags |= flag;
        const auto hdr = source.pack();
        CHECK(filters(hdr) == std::vector{distortion, bloom, tone, sharpen, palette});
        CHECK(hdr.images.filters.route.outlines_before_resolve());
        CHECK(hdr.images.final[1] == 0.0F);
        CHECK(hdr.images.edge[4] == 1.0F / 85.0F);
        CHECK(hdr.images.edge[14] == 1.0F);
        CHECK(hdr.images.filters.sharpen == std::array{1.0F / 128.0F, 1.0F / 96.0F, 0.5F, 0.0F});
        CHECK(hdr.images.filters.bloom.horizontal[0] == 1.0F / 64.0F);
        CHECK(hdr.images.filters.bloom.horizontal[1] == 1.0F / 48.0F);

        packet.post.flags ^= KHAOZ_RENDER_POST_HDR;
        const auto ldr = source.pack();
        CHECK(filters(ldr) == std::vector{distortion, sharpen, palette, bloom});
        CHECK(ldr.images.final[1] == 1.0F);

        packet.temporal_resolve.sharpness = 0.0F;
        const auto soft = source.pack();
        CHECK(filters(soft) == std::vector{distortion, palette, bloom});
        std::span<const std::byte> bytes;
        REQUIRE(soft.images.image(KHAOZ_RENDER_IMAGE_SHARPEN, bytes));
        CHECK(bytes.empty());

        packet.temporal_resolve = {};
        source.last.view.frame_index = packet.view.frame_index;
        const auto later = source.pack();
        CHECK(filters(later) == std::vector{distortion, palette, edge, bloom});
        CHECK_FALSE(later.images.filters.route.outlines_before_resolve());
        CHECK(later.images.filters.bloom.horizontal[0] == 1.0F / 43.0F);
        REQUIRE(later.images.image(KHAOZ_RENDER_IMAGE_TEMPORAL_RESOLVE, bytes));
        CHECK(bytes.empty());
    }
}

} // namespace khaoz::render
