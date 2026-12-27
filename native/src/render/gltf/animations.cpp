#include "animations.hpp"

#include "common/fp_scope.hpp"
#include "document.hpp"
#include "geometry_streams.hpp"
#include "refusal.hpp"
#include "render/frame_math.hpp"
#include "skin_budget.hpp"
#include "tables.hpp"
#include "work.hpp"

#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <span>
#include <vector>

namespace khaoz::render::gltf {
namespace {

constexpr auto untracked = std::numeric_limits<std::uint32_t>::max();

float duration_with(float duration, float key) noexcept {
    if (duration == key)
        return std::signbit(key) ? duration : key;
    return duration > key || std::isnan(duration) ? duration : key;
}

std::uint32_t key_source(std::uint32_t key, interpolation mode) noexcept {
    return mode == interpolation::cubic_spline ? 3 * key + 1 : key;
}

clip_channel read_channel(animation_clip& clip, geometry_streams& streams, std::span<const checked_accessor> shapes,
                          const animation_sampler_row& sampler, subject at, bool rotation) {
    const auto& shape = shapes[sampler.output.get()];
    const auto expected = rotation ? element_type::vec4 : element_type::vec3;
    if ((shape.view || shape.sparse) && shape.element != expected)
        refuse(refusal_reason::animation_output_format, at, static_cast<std::uint64_t>(shape.element),
               static_cast<std::uint64_t>(expected));
    if (rotation && shape.sparse)
        refuse(refusal_reason::animation_sparse_rotation, at, sampler.output.get());

    const auto count = sampler_key_count(sampler, shapes);
    const clip_channel channel{static_cast<std::uint32_t>(clip.times.size()),
                               static_cast<std::uint32_t>(rotation ? clip.quaternions.size() : clip.vectors.size()),
                               count, sampler.mode == interpolation::step ? 1U : 0U};
    if (count == 0)
        return channel;
    const auto times = streams.bind(sampler.input);
    const auto values = streams.bind(sampler.output);
    for (std::uint32_t key = 0; key < count; ++key) {
        clip.times.push_back(times.vector_at(key)[0]);
        const auto value = values.vector_at(key_source(key, sampler.mode));
        if (rotation)
            clip.quaternions.push_back(value);
        else
            clip.vectors.push_back({value[0], value[1], value[2]});
    }
    clip.duration = duration_with(clip.duration, clip.times.back());
    return channel;
}

animation_clip read_clip(const animation_row& animation, const loaded_document& document, geometry_streams& streams,
                         std::span<std::uint32_t> tracks_of, clip_key_budget budget, subject whole) {
    animation_clip clip{animation.name, 0.0F, {}, {}, {}, {}};
    clip.times.reserve(budget.vector_keys + budget.quaternion_keys);
    clip.vectors.reserve(budget.vector_keys);
    clip.quaternions.reserve(budget.quaternion_keys);

    for (const auto& channel : animation.channels) {
        if (channel.missing_node)
            refuse(refusal_reason::index_out_of_range, whole, *channel.missing_node, document.tables.nodes.size());
        if (!channel.node)
            continue;
        const auto node = channel.node->get();
        auto& track_index = tracks_of[node];
        if (track_index == untracked) {
            track_index = static_cast<std::uint32_t>(clip.tracks.size());
            clip.tracks.push_back({static_cast<std::int32_t>(node)});
        }
        if (!is_pose_channel(channel))
            continue;

        auto& track = clip.tracks[track_index];
        const auto sampler = animation.first_sampler + channel.sampler;
        const auto read =
            read_channel(clip, streams, document.content.accessors, document.tables.animation_samplers[sampler],
                         {gltf_table::animation_samplers, sampler}, channel.property == animated_property::rotation);
        switch (channel.property) {
        case animated_property::translation:
            track.translation = read;
            track.channels |= static_cast<std::uint32_t>(clip_channels::translation);
            break;
        case animated_property::rotation:
            track.rotation = read;
            track.channels |= static_cast<std::uint32_t>(clip_channels::rotation);
            break;
        case animated_property::scale:
            track.scale = read;
            track.channels |= static_cast<std::uint32_t>(clip_channels::scale);
            break;
        default:
            break;
        }
    }

    std::erase_if(clip.tracks, [&](const clip_track& track) {
        tracks_of[static_cast<std::uint32_t>(track.node)] = untracked;
        return track.channels == 0;
    });
    return clip;
}

} // namespace

std::vector<animation_clip> read_animations(const loaded_document& document, work_count& work) {
    const auto& animations = document.tables.animations;
    if (animations.empty())
        return {};
    std::vector<clip_key_budget> budgets(animations.size());
    budget_animation_keys(document.tables, document.content.accessors, work, budgets);
    const fp::FpScope scope;
    geometry_streams streams(document.content.accessors, work);
    std::vector<std::uint32_t> tracks_of(document.tables.nodes.size(), untracked);
    std::vector<animation_clip> clips;
    clips.reserve(animations.size());
    for (std::uint32_t index = 0; index < animations.size(); ++index) {
        clips.push_back(read_clip(animations[index], document, streams, tracks_of, budgets[index],
                                  {gltf_table::animations, index}));
    }
    return clips;
}

} // namespace khaoz::render::gltf
