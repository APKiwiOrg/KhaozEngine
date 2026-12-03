#pragma once

#include "checkpoint_archive.hpp"
#include "physics/world/world.hpp"

#include <string>
#include <string_view>

namespace khaoz::physics {

inline std::string indexed(std::string_view name, uint64_t id) {
    return std::string(name) + '[' + std::to_string(id) + ']';
}

class TraceFields {
  public:
    explicit TraceFields(CheckpointWriter& out, std::string prefix = {}) : out_(out), prefix_(std::move(prefix)) {}

    TraceFields group(std::string_view name) const { return TraceFields(out_, path(name)); }

    void bits(std::string_view name, uint64_t value) const {
        const auto field = path(name);
        out_(value);
        out_.count(field.size());
        out_(0u);
        for (const auto ch : field)
            out_(uint8_t(ch));
    }

    void real(std::string_view name, float value) const { bits(name, std::bit_cast<uint32_t>(value)); }

    void vector(std::string_view name, khaoz_vec3 value) const {
        const auto fields = group(name);
        fields.real("x", value.x);
        fields.real("y", value.y);
        fields.real("z", value.z);
    }

    void vector(std::string_view name, JPH::Vec3Arg value) const { vector(name, from_vec(value)); }

    void rotation(std::string_view name, khaoz_quat value) const {
        const auto fields = group(name);
        fields.real("x", value.x);
        fields.real("y", value.y);
        fields.real("z", value.z);
        fields.real("w", value.w);
    }

    void pose(const khaoz_pose& value) const {
        vector("position", value.position);
        rotation("rotation", value.orientation);
    }

    void frame(const JPH::Mat44& value) const {
        vector("x", value.GetColumn3(0));
        vector("y", value.GetColumn3(1));
        vector("z", value.GetColumn3(2));
        vector("translation", value.GetTranslation());
    }

  private:
    std::string path(std::string_view name) const {
        return prefix_.empty() ? std::string(name) : prefix_ + '.' + std::string(name);
    }

    CheckpointWriter& out_;
    std::string prefix_;
};

void append_shape_address(std::string& output, const BodyEntry& body, uint32_t packed);
std::string shape_address(const BodyEntry& body, uint32_t packed);
void trace_sleep(const TraceFields& trace, const JPH::MotionProperties& motion);
void trace_contact_cache(const TraceFields& trace, const JPH::PhysicsSystem& physics,
                         const std::unordered_map<uint32_t, const BodyEntry*>& live_bodies);

} // namespace khaoz::physics
