#include "frame_packet.hpp"

#include <array>
#include <bit>
#include <cstddef>
#include <cstring>
#include <limits>

static_assert(std::endian::native == std::endian::little);
static_assert(sizeof(float) == 4 && std::numeric_limits<float>::is_iec559);

#define PIN_SIZE(record, size)                                                                                         \
    static_assert(sizeof(khaoz_render_##record) == (size) && (size) % KHAOZ_RENDER_PACKET_ALIGNMENT == 0)
#define PIN_FIELD(record, field, offset) static_assert(offsetof(khaoz_render_##record, field) == (offset))

PIN_SIZE(packet_header, 16);
PIN_FIELD(packet_header, version, 0);
PIN_FIELD(packet_header, header_size, 4);
PIN_FIELD(packet_header, total_size, 8);
PIN_FIELD(packet_header, block_count, 12);

PIN_SIZE(packet_block, 24);
PIN_FIELD(packet_block, kind, 0);
PIN_FIELD(packet_block, offset, 4);
PIN_FIELD(packet_block, size, 8);
PIN_FIELD(packet_block, count, 12);
PIN_FIELD(packet_block, stride, 16);
PIN_FIELD(packet_block, revision, 20);

PIN_SIZE(frame_view, 344);
PIN_FIELD(frame_view, frame_index, 0);
PIN_FIELD(frame_view, absolute_view_projection, 8);
PIN_FIELD(frame_view, view, 72);
PIN_FIELD(frame_view, projection, 136);
PIN_FIELD(frame_view, view_projection, 200);
PIN_FIELD(frame_view, render_origin, 264);
PIN_FIELD(frame_view, jitter_pixels, 276);
PIN_FIELD(frame_view, jitter_clip, 284);
PIN_FIELD(frame_view, camera_position, 292);
PIN_FIELD(frame_view, viewport_x, 304);
PIN_FIELD(frame_view, viewport_y, 308);
PIN_FIELD(frame_view, viewport_width, 312);
PIN_FIELD(frame_view, viewport_height, 316);
PIN_FIELD(frame_view, internal_width, 320);
PIN_FIELD(frame_view, internal_height, 324);
PIN_FIELD(frame_view, display_width, 328);
PIN_FIELD(frame_view, display_height, 332);
PIN_FIELD(frame_view, camera_cut, 336);
PIN_FIELD(frame_view, effect_time_seconds, 340);

PIN_SIZE(rigid_instance, 176);
PIN_FIELD(rigid_instance, mesh_key, 0);
PIN_FIELD(rigid_instance, motion_key, 8);
PIN_FIELD(rigid_instance, anchor_x, 16);
PIN_FIELD(rigid_instance, anchor_y, 24);
PIN_FIELD(rigid_instance, anchor_z, 32);
PIN_FIELD(rigid_instance, transform, 40);
PIN_FIELD(rigid_instance, tint, 104);
PIN_FIELD(rigid_instance, emissive, 120);
PIN_FIELD(rigid_instance, dissolve_edge_color, 136);
PIN_FIELD(rigid_instance, specular, 152);
PIN_FIELD(rigid_instance, shininess, 156);
PIN_FIELD(rigid_instance, dissolve, 160);
PIN_FIELD(rigid_instance, dissolve_edge_width, 164);
PIN_FIELD(rigid_instance, dissolve_complement, 168);
PIN_FIELD(rigid_instance, flags, 172);

PIN_SIZE(post_settings, 152);
PIN_SIZE(quality_settings, 8);
PIN_SIZE(required_features, 8);
static_assert(sizeof(khaoz_render_line_vertex) == 28);
PIN_FIELD(line_vertex, color, 12);

PIN_SIZE(prepare_results, 16);
PIN_FIELD(prepare_results, packet_digest, 0);
PIN_FIELD(prepare_results, block_count, 8);
PIN_FIELD(prepare_results, rigid_instance_count, 12);

PIN_SIZE(record_results, 40);
PIN_FIELD(record_results, recorded_pass_count, 0);
PIN_FIELD(record_results, recorded_draw_count, 4);
PIN_FIELD(record_results, scene_draw_count, 8);
PIN_FIELD(record_results, drawn_rigid_instance_count, 12);
PIN_FIELD(record_results, visible_rigid_instance_count, 16);
PIN_FIELD(record_results, culled_rigid_instance_count, 20);
PIN_FIELD(record_results, shadow_only_rigid_instance_count, 24);
PIN_FIELD(record_results, rigid_instance_upload_bytes, 28);
PIN_FIELD(record_results, rigid_triangle_count, 32);

PIN_SIZE(refusal, 56);
PIN_FIELD(refusal, reason, 0);
PIN_FIELD(refusal, descriptor_value, 4);
PIN_FIELD(refusal, device, 8);
PIN_FIELD(refusal, renderer, 16);
PIN_FIELD(refusal, block_index, 24);
PIN_FIELD(refusal, block_kind, 28);
PIN_FIELD(refusal, expected, 32);
PIN_FIELD(refusal, actual, 40);
PIN_FIELD(refusal, feature, 48);
PIN_FIELD(refusal, reserved, 52);

#undef PIN_FIELD
#undef PIN_SIZE

namespace khaoz::render {

namespace {

constexpr uint32_t no_block = KHAOZ_RENDER_PACKET_NO_BLOCK;
constexpr uint32_t alignment = KHAOZ_RENDER_PACKET_ALIGNMENT;
constexpr uint64_t header_bytes = sizeof(khaoz_render_packet_header);
constexpr uint64_t block_bytes = sizeof(khaoz_render_packet_block);

struct block_shape {
    uint32_t kind;
    uint32_t stride;
    bool singleton{};
};

constexpr std::array block_shapes{
    block_shape{KHAOZ_RENDER_BLOCK_FRAME_VIEW, sizeof(khaoz_render_frame_view), true},
    block_shape{KHAOZ_RENDER_BLOCK_RIGID_INSTANCES, sizeof(khaoz_render_rigid_instance)},
    block_shape{KHAOZ_RENDER_BLOCK_POST_SETTINGS, sizeof(khaoz_render_post_settings), true},
    block_shape{KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS, sizeof(khaoz_render_quality_settings), true},
    block_shape{KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES, sizeof(khaoz_render_required_features), true},
    block_shape{KHAOZ_RENDER_BLOCK_DISPLAY_LINES, sizeof(khaoz_render_line_vertex)},
};

struct block_range {
    uint32_t index{no_block};
    khaoz_render_packet_block block{};

    uint64_t end() const noexcept { return uint64_t{block.offset} + block.size; }

    bool overlaps(const block_range& other) const noexcept {
        return block.size != 0 && other.block.size != 0 && block.offset < other.end() && other.block.offset < end();
    }
};

struct packet_expectation {
    khaoz_render_reason reason{};
    uint64_t expected{};
    uint64_t actual{};
    uint32_t index{no_block};
    uint32_t kind{};
};

bool invalid(khaoz_render_refusal& refusal, const packet_expectation& details) noexcept {
    refusal.reason = details.reason;
    refusal.block_index = details.index;
    refusal.block_kind = details.kind;
    refusal.expected = details.expected;
    refusal.actual = details.actual;
    return false;
}

struct packet_bounds {
    uint64_t table_end;
    uint32_t size;
};

bool validate_block(const block_range& candidate, const packet_bounds& bounds,
                    std::array<block_range, block_shapes.size()>& ranges, khaoz_render_refusal& refusal) noexcept {
    const auto& block = candidate.block;
    auto fail = [&](packet_expectation details) {
        details.index = candidate.index;
        details.kind = block.kind;
        return invalid(refusal, details);
    };

    for (std::size_t slot = 0; slot < block_shapes.size(); ++slot) {
        const auto& shape = block_shapes[slot];
        if (block.kind != shape.kind)
            continue;

        auto& range = ranges[slot];
        if (range.index != no_block)
            return fail(
                {.reason = KHAOZ_RENDER_REASON_BLOCK_DUPLICATE, .expected = range.index, .actual = candidate.index});
        if (block.stride != shape.stride)
            return fail({.reason = KHAOZ_RENDER_REASON_BLOCK_STRIDE, .expected = shape.stride, .actual = block.stride});
        const auto payload_bytes = uint64_t{block.count} * block.stride;
        if (block.size != payload_bytes)
            return fail({.reason = KHAOZ_RENDER_REASON_BLOCK_SIZE, .expected = payload_bytes, .actual = block.size});
        if (shape.singleton && block.count != 1)
            return fail({.reason = KHAOZ_RENDER_REASON_BLOCK_COUNT, .expected = 1, .actual = block.count});
        if (block.kind == KHAOZ_RENDER_BLOCK_DISPLAY_LINES && block.count % 2 != 0)
            return fail(
                {.reason = KHAOZ_RENDER_REASON_BLOCK_COUNT, .expected = block.count - 1, .actual = block.count});
        if (block.offset % alignment != 0)
            return fail({.reason = KHAOZ_RENDER_REASON_BLOCK_ALIGNMENT, .expected = alignment, .actual = block.offset});
        if (block.offset < bounds.table_end)
            return fail(
                {.reason = KHAOZ_RENDER_REASON_BLOCK_BOUNDS, .expected = bounds.table_end, .actual = block.offset});
        if (candidate.end() > bounds.size)
            return fail(
                {.reason = KHAOZ_RENDER_REASON_BLOCK_BOUNDS, .expected = bounds.size, .actual = candidate.end()});
        for (const auto& previous : ranges) {
            if (candidate.overlaps(previous))
                return fail({.reason = KHAOZ_RENDER_REASON_BLOCK_OVERLAP,
                             .expected = previous.index,
                             .actual = candidate.index});
        }
        range = candidate;
        return true;
    }

    return fail({.reason = KHAOZ_RENDER_REASON_BLOCK_KIND, .expected = 0, .actual = block.kind});
}

uint64_t hash_bytes(uint64_t hash, std::span<const std::byte> bytes) noexcept {
    for (auto value : bytes)
        hash = (hash ^ std::to_integer<uint8_t>(value)) * UINT64_C(1099511628211);
    return hash;
}

uint64_t hash_block(uint64_t hash, const uint8_t* bytes, const khaoz_render_packet_block& block) noexcept {
    const std::array prefix{block.kind, block.size};
    hash = hash_bytes(hash, std::as_bytes(std::span{prefix}));
    return hash_bytes(hash, std::as_bytes(std::span{bytes + block.offset, block.size}));
}

std::span<const std::byte> payload(const uint8_t* bytes, const block_range& range) noexcept {
    return std::as_bytes(std::span{bytes + range.block.offset, range.block.size});
}

template <class T> void read_optional(T& record, const uint8_t* bytes, const block_range& range) noexcept {
    record = {};
    if (range.index != no_block)
        std::memcpy(&record, bytes + range.block.offset, sizeof(record));
}

} // namespace

bool read_frame_packet(const void* packet, uint32_t size, frame_packet& frame, khaoz_render_refusal& refusal) noexcept {
    if (packet == nullptr || size < header_bytes)
        return invalid(refusal, {.reason = KHAOZ_RENDER_REASON_PACKET_BUFFER,
                                 .expected = header_bytes,
                                 .actual = packet == nullptr ? 0 : size});
    // The packet ABI checks the borrowed address modulo its alignment before reading it.
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
    if (const auto remainder = reinterpret_cast<uintptr_t>(packet) % alignment; remainder != 0)
        return invalid(refusal,
                       {.reason = KHAOZ_RENDER_REASON_PACKET_ALIGNMENT, .expected = alignment, .actual = remainder});

    khaoz_render_packet_header header{};
    std::memcpy(&header, packet, sizeof(header));
    if (header.version != KHAOZ_RENDER_PACKET_VERSION)
        return invalid(refusal, {.reason = KHAOZ_RENDER_REASON_PACKET_VERSION,
                                 .expected = KHAOZ_RENDER_PACKET_VERSION,
                                 .actual = header.version});
    if (header.header_size != header_bytes)
        return invalid(
            refusal,
            {.reason = KHAOZ_RENDER_REASON_PACKET_HEADER_SIZE, .expected = header_bytes, .actual = header.header_size});
    if (header.total_size != size)
        return invalid(
            refusal, {.reason = KHAOZ_RENDER_REASON_PACKET_TOTAL_SIZE, .expected = size, .actual = header.total_size});
    const auto table_end = header_bytes + uint64_t{header.block_count} * block_bytes;
    if (table_end > size)
        return invalid(refusal,
                       {.reason = KHAOZ_RENDER_REASON_PACKET_TABLE_BOUNDS, .expected = table_end, .actual = size});

    const auto* bytes = static_cast<const uint8_t*>(packet);
    std::array<block_range, block_shapes.size()> ranges{};
    for (uint32_t i = 0; i < header.block_count; ++i) {
        block_range candidate{.index = i};
        std::memcpy(&candidate.block, bytes + header_bytes + uint64_t{i} * block_bytes, sizeof(candidate.block));
        if (!validate_block(candidate, {.table_end = table_end, .size = size}, ranges, refusal))
            return false;
    }

    const auto& [view, rigid, post, quality, features, lines] = ranges;
    if (view.index == no_block)
        return invalid(refusal, {.reason = KHAOZ_RENDER_REASON_BLOCK_MISSING,
                                 .expected = 1,
                                 .actual = 0,
                                 .kind = KHAOZ_RENDER_BLOCK_FRAME_VIEW});

    read_optional(frame.view, bytes, view);
    read_optional(frame.post, bytes, post);
    read_optional(frame.quality, bytes, quality);
    khaoz_render_required_features required{};
    read_optional(required, bytes, features);
    frame.required_features = required.bits;
    frame.rigid = payload(bytes, rigid);
    frame.lines = payload(bytes, lines);
    uint64_t digest = UINT64_C(14695981039346656037);
    for (uint32_t i = 0; i < header.block_count; ++i) {
        khaoz_render_packet_block block{};
        std::memcpy(&block, bytes + header_bytes + uint64_t{i} * block_bytes, sizeof(block));
        digest = hash_block(digest, bytes, block);
    }
    frame.results = {digest, header.block_count, rigid.block.count};
    return true;
}

void frame_packet::pack(prepared_frame& frame, khaoz_gpu_backend backend, mesh_cutoff_lookup cutoff) const {
    const auto line_count = lines.size() / sizeof(khaoz_render_line_vertex);
    frame.images.rigid.reserve(results.rigid_instance_count);
    frame.images.display_lines.reserve(line_count);

    frame.view = view;
    frame.post = post;
    frame.quality = quality;
    frame.results = results;
    frame.required_features = required_features;
    frame.images.rigid.pack(rigid, view, cutoff);
    frame.images.pack_uniforms(view, post, backend);
    frame.images.display_lines.resize(line_count);
    if (!lines.empty())
        std::memcpy(frame.images.display_lines.data(), lines.data(), lines.size());
}

uint32_t prepared_frame::first_unported_feature() const noexcept {
    uint64_t features = required_features;
    const auto require = [&](khaoz_render_feature feature, bool enabled) {
        if (enabled)
            features |= UINT64_C(1) << (static_cast<uint32_t>(feature) - 1U);
    };
    require(KHAOZ_RENDER_FEATURE_SKY, post.background == KHAOZ_RENDER_BACKGROUND_SKY);
    require(KHAOZ_RENDER_FEATURE_ATMOSPHERE, post.background == KHAOZ_RENDER_BACKGROUND_ATMOSPHERE);
    require(KHAOZ_RENDER_FEATURE_LDR, (post.flags & KHAOZ_RENDER_POST_HDR) == 0);
    require(KHAOZ_RENDER_FEATURE_COLOR_GRADE, post.grade_strength != 0.0F);
    require(KHAOZ_RENDER_FEATURE_DIRECTIONAL_INDIRECT, post.indirect_mode == KHAOZ_RENDER_INDIRECT_DIRECTIONAL);
    require(KHAOZ_RENDER_FEATURE_SUPERSAMPLING,
            quality.render_scale == KHAOZ_RENDER_SCALE_MATCH_VIEWPORT &&
                (view.internal_width > view.display_width || view.internal_height > view.display_height));
    return features == 0 ? 0 : static_cast<uint32_t>(std::countr_zero(features) + 1);
}

} // namespace khaoz::render
