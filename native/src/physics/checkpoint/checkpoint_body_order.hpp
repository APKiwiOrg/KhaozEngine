#pragma once

#include <Jolt/Jolt.h>
#include <Jolt/Physics/Body/BodyID.h>

#include <vector>

namespace khaoz::physics {

class CheckpointBodyOrder {
  public:
    explicit CheckpointBodyOrder(size_t capacity) {
        sequence.reserve(capacity);
        free.reserve(capacity);
    }

    bool matches(size_t bodies) const { return complete_ && sequence.size() - free.size() == bodies; }

    void added(JPH::BodyID id) {
        if (!complete_)
            return;
        const auto index = id.GetIndex();
        if (index > sequence.size() || (index < sequence.size() && (free.empty() || free.back() != index))) {
            complete_ = false;
            return;
        }
        if (index == sequence.size())
            sequence.push_back(id.GetSequenceNumber());
        else {
            sequence[index] = id.GetSequenceNumber();
            free.pop_back();
        }
    }

    void removed(JPH::BodyID id) {
        if (complete_)
            free.push_back(id.GetIndex());
    }

    std::vector<uint8_t> sequence;
    std::vector<uint32_t> free;

  private:
    bool complete_ = true;
};

} // namespace khaoz::physics
