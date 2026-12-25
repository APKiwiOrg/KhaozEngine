#pragma once

#include "frame_math.hpp"
#include "khaoz/khaoz_render.h"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <span>
#include <utility>
#include <vector>

namespace khaoz::render {

// Poses by motion key. The last one recorded for a key wins.
template <class Pose> class keyed_poses {
  public:
    // Makes room, so that clearing and recording this many poses cannot fail.
    void reserve(uint32_t count) {
        if (count > entries_.size())
            entries_.resize(count);
        if (const auto buckets = bucket_count(count); buckets > buckets_.size())
            buckets_.resize(buckets);
    }

    void clear(uint32_t count) noexcept {
        used_ = 0;
        const auto buckets = bucket_count(count);
        mask_ = buckets == 0 ? 0 : buckets - 1;
        std::fill_n(buckets_.begin(), buckets, UINT32_MAX);
    }

    void record(uint64_t key, const Pose& pose) noexcept {
        auto& index = buckets_[bucket(key)];
        if (index == UINT32_MAX) {
            index = used_++;
            entries_[index].key = key;
        }
        entries_[index].pose = pose;
    }

    [[nodiscard]] const Pose* find(uint64_t key) const noexcept {
        if (used_ == 0 || key == 0)
            return nullptr;
        const auto index = buckets_[bucket(key)];
        return index == UINT32_MAX ? nullptr : &entries_[index].pose;
    }

    [[nodiscard]] uint32_t size() const noexcept { return used_; }

  private:
    struct entry {
        uint64_t key;
        Pose pose;
    };

    static std::size_t bucket_count(uint32_t count) noexcept {
        return count == 0 ? 0 : std::bit_ceil(std::size_t{count} * 2);
    }

    [[nodiscard]] std::size_t bucket(uint64_t key) const noexcept {
        auto slot = frame_key_bucket(key, mask_);
        while (buckets_[slot] != UINT32_MAX && entries_[buckets_[slot]].key != key)
            slot = (slot + 1) & mask_;
        return slot;
    }

    std::vector<uint32_t> buckets_;
    std::vector<entry> entries_;
    std::size_t mask_{};
    uint32_t used_{};
};

struct rigid_pose {
    std::array<float, 16> world;
    std::array<int64_t, 3> anchor;
    bool anchored;
};

struct skin_pose {
    std::array<float, 16> world;
    uint32_t first_bone;
    uint32_t bone_count;
};

// Skinned rows and the palette they index.
struct skin_rows {
    std::span<const std::byte> rows;
    std::span<const std::byte> bones;
};

// The rigid draws of one Begin whose keys the next one may read.
class rigid_poses {
  public:
    // Returns how many rows count and makes room for them, so that collecting them cannot fail.
    uint32_t reserve(std::span<const std::byte> rows);
    void collect(std::span<const std::byte> rows, uint32_t count) noexcept;
    [[nodiscard]] const rigid_pose* find(uint64_t key) const noexcept { return poses_.find(key); }
    [[nodiscard]] uint32_t size() const noexcept { return poses_.size(); }

  private:
    keyed_poses<rigid_pose> poses_;
};

// The same for skins, with a copy of their bones.
class skin_poses {
  public:
    uint32_t reserve(const skin_rows& submitted);
    void collect(const skin_rows& submitted, uint32_t count) noexcept;
    [[nodiscard]] const skin_pose* find(uint64_t key) const noexcept { return poses_.find(key); }
    [[nodiscard]] uint32_t size() const noexcept { return poses_.size(); }
    [[nodiscard]] std::span<const khaoz_render_bone_matrix> bones(const skin_pose& pose) const noexcept {
        return std::span{bones_}.subspan(pose.first_bone, pose.bone_count);
    }

  private:
    keyed_poses<skin_pose> poses_;
    std::vector<khaoz_render_bone_matrix> bones_;
};

// What a frame can read and what it leaves for the next one. The replay holds a generation that no record delivered.
template <class Poses> struct motion_generations {
    Poses previous;
    Poses current;
    Poses pending;
    Poses replay;
    bool carry{};

    [[nodiscard]] const Poses& prior(bool advance) const noexcept {
        const auto& incoming = carry ? current : replay;
        return advance ? incoming : previous;
    }

    void note_recorded(bool advance) noexcept {
        if (advance)
            std::swap(previous, carry ? current : replay);
        std::swap(current, pending);
    }
};

} // namespace khaoz::render
