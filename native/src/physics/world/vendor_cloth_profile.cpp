#include "cost_probe.hpp"

#if defined(JPH_EXTERNAL_PROFILE)
#include <Jolt/Jolt.h>

#include <Jolt/Core/Profiler.h>

#include <cstring>
#include <string_view>

namespace {
using namespace khaoz::physics;

VendorClothPhase phase_for(std::string_view name) noexcept {
    constexpr std::string_view prefix = "SoftBodyMotionProperties::";
    const auto start = name.find(prefix);
    if (start == name.npos)
        return VendorClothPhase::none;
    name.remove_prefix(start + prefix.size());
    if (const auto arguments = name.find('('); arguments != name.npos)
        name.remove_suffix(name.size() - arguments);
    if (name == "ApplyCollisionConstraintsAndUpdateVelocities")
        return VendorClothPhase::none;
    if (name == "DetermineCollidingShapes" || name == "DetermineCollisionPlanes" || name == "DetermineSensorCollisions")
        return VendorClothPhase::collision;
    if (name.starts_with("Apply") || name == "IntegratePositions")
        return VendorClothPhase::solve;
    return VendorClothPhase::none;
}
} // namespace

JPH::ExternalProfileMeasurement::ExternalProfileMeasurement(const char* name, JPH::uint32) {
    VendorClothRecord record{};
    if (vendor_cloth_active())
        record = begin_vendor_cloth(phase_for(name));
    static_assert(sizeof(record) <= sizeof(mUserData));
    std::memcpy(mUserData, &record, sizeof(record));
}

JPH::ExternalProfileMeasurement::~ExternalProfileMeasurement() {
    VendorClothRecord record;
    std::memcpy(&record, mUserData, sizeof(record));
    end_vendor_cloth(record);
}
#endif
