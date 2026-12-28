#include "storage.hpp"

#include "failure.hpp"

#include <algorithm>
#include <cstring>

namespace khaoz::render::animation {
namespace {

template <class Desc> void require_header(const Desc& desc) {
    if (desc.size != sizeof(Desc))
        refuse(KHAOZ_ANIMATION_REASON_DESCRIPTOR_SIZE, {KHAOZ_ANIMATION_FIELD_DESCRIPTOR}, {sizeof(Desc), desc.size},
               "An animation descriptor has the wrong size");
    if (desc.version != KHAOZ_ANIMATION_DESCRIPTOR_VERSION)
        refuse(KHAOZ_ANIMATION_REASON_DESCRIPTOR_VERSION, {KHAOZ_ANIMATION_FIELD_DESCRIPTOR},
               {KHAOZ_ANIMATION_DESCRIPTOR_VERSION, desc.version}, "An animation descriptor has an unknown version");
}

void require_table(const void* rows, uint32_t count, uint32_t field) {
    if (rows == nullptr && count != 0)
        refuse(KHAOZ_ANIMATION_REASON_SLICE, {field}, {count, 0}, "An animation table has a count and no rows");
}

void require_stride(uint32_t stride, size_t size, uint32_t count, where at) {
    if (count != 0 && stride != size)
        refuse(KHAOZ_ANIMATION_REASON_SLICE, at, {size, stride}, "An animation table has the wrong stride");
}

// The sizes of the two tables a channel points into.
struct channel_tables {
    uint32_t times;
    uint32_t values;
};

void require_range(const khaoz_animation_channel& channel, channel_tables sizes, uint32_t track) {
    const uint64_t time_end = uint64_t{channel.first_time} + channel.count;
    const uint64_t value_end = uint64_t{channel.first_value} + channel.count;
    if (time_end > sizes.times)
        refuse(KHAOZ_ANIMATION_REASON_RANGE, {KHAOZ_ANIMATION_FIELD_TIMES, track}, {sizes.times, time_end},
               "A channel's times end outside the clip");
    if (value_end > sizes.values)
        refuse(KHAOZ_ANIMATION_REASON_RANGE, {KHAOZ_ANIMATION_FIELD_TRACKS, track}, {sizes.values, value_end},
               "A channel's values end outside the clip");
}

} // namespace

std::shared_ptr<const skeleton_data> read_skeleton(const khaoz_animation_skeleton_desc& desc) {
    require_header(desc);
    require_table(desc.nodes, desc.node_count, KHAOZ_ANIMATION_FIELD_NODES);
    require_stride(desc.node_stride, sizeof(khaoz_animation_node), desc.node_count, {KHAOZ_ANIMATION_FIELD_NODES});
    require_table(desc.joints, desc.joint_count, KHAOZ_ANIMATION_FIELD_JOINTS);

    auto data = std::make_shared<skeleton_data>();
    data->parents.resize(desc.node_count);
    data->rest.resize(desc.node_count);
    for (uint32_t node = 0; node < desc.node_count; ++node) {
        const khaoz_animation_node& row = desc.nodes[node];
        if (row.parent >= 0 && static_cast<uint32_t>(row.parent) >= node)
            refuse(KHAOZ_ANIMATION_REASON_TOPOLOGY, {KHAOZ_ANIMATION_FIELD_NODES, KHAOZ_ANIMATION_NONE, node},
                   {node, static_cast<uint64_t>(row.parent)}, "A skeleton node does not follow its parent");
        data->parents[node] = row.parent;
        std::memcpy(static_cast<void*>(&data->rest[node]), &row.rest, sizeof(pose));
    }
    data->joints.assign(desc.joints, desc.joints + desc.joint_count);
    for (uint32_t joint = 0; joint < desc.joint_count; ++joint)
        if (data->joints[joint] < 0 || static_cast<uint32_t>(data->joints[joint]) >= desc.node_count)
            refuse(KHAOZ_ANIMATION_REASON_RANGE, {KHAOZ_ANIMATION_FIELD_JOINTS, KHAOZ_ANIMATION_NONE, joint},
                   {desc.node_count, static_cast<uint64_t>(data->joints[joint])}, "A joint names no skeleton node");
    return data;
}

std::shared_ptr<const clip_data> read_clip(const khaoz_animation_clip_desc& desc) {
    require_header(desc);
    require_table(desc.tracks, desc.track_count, KHAOZ_ANIMATION_FIELD_TRACKS);
    require_stride(desc.track_stride, sizeof(khaoz_animation_track), desc.track_count, {KHAOZ_ANIMATION_FIELD_TRACKS});
    require_table(desc.times, desc.time_count, KHAOZ_ANIMATION_FIELD_TIMES);
    require_table(desc.vectors, desc.vector_count, KHAOZ_ANIMATION_FIELD_VECTORS);
    require_table(desc.quaternions, desc.quaternion_count, KHAOZ_ANIMATION_FIELD_QUATERNIONS);

    auto data = std::make_shared<clip_data>();
    data->tracks.assign(desc.tracks, desc.tracks + desc.track_count);
    data->times.assign(desc.times, desc.times + desc.time_count);
    data->vectors.resize(desc.vector_count);
    if (desc.vector_count != 0)
        std::memcpy(data->vectors.data(), desc.vectors, size_t{desc.vector_count} * sizeof(frame_vec3));
    data->quaternions.resize(desc.quaternion_count);
    if (desc.quaternion_count != 0)
        std::memcpy(data->quaternions.data(), desc.quaternions, size_t{desc.quaternion_count} * sizeof(quaternion));

    for (uint32_t index = 0; index < desc.track_count; ++index) {
        const khaoz_animation_track& track = data->tracks[index];
        if ((track.channels & KHAOZ_ANIMATION_CHANNEL_TRANSLATION) != 0)
            require_range(track.translation, {desc.time_count, desc.vector_count}, index);
        if ((track.channels & KHAOZ_ANIMATION_CHANNEL_ROTATION) != 0)
            require_range(track.rotation, {desc.time_count, desc.quaternion_count}, index);
        if ((track.channels & KHAOZ_ANIMATION_CHANNEL_SCALE) != 0)
            require_range(track.scale, {desc.time_count, desc.vector_count}, index);
        if (track.node >= 0)
            data->node_limit = std::max(data->node_limit, static_cast<uint32_t>(track.node) + 1U);
    }
    return data;
}

std::shared_ptr<const mask_data> read_mask(const khaoz_animation_mask_desc& desc) {
    require_header(desc);
    require_table(desc.weights, desc.count, KHAOZ_ANIMATION_FIELD_WEIGHTS);
    auto data = std::make_shared<mask_data>();
    data->weights.assign(desc.weights, desc.weights + desc.count);
    return data;
}

} // namespace khaoz::render::animation
