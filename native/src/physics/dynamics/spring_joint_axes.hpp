#pragma once

#include "khaoz/khaoz_dynamics.h"

#include <Jolt/Jolt.h>
#include <Jolt/Physics/Constraints/SixDOFConstraint.h>

#include <algorithm>
#include <cmath>
#include <span>
#include <tuple>

namespace khaoz::physics {

struct SpringJointAxes {
    using Axis = JPH::SixDOFConstraintSettings::EAxis;

    static std::span<const Axis> position_axes(uint32_t kind) {
        static constexpr Axis rotation[]{Axis::RotationX, Axis::RotationY, Axis::RotationZ};
        if (kind == KHAOZ_CONSTRAINT_BALL_SOCKET)
            return {};
        return std::span(rotation).subspan(kind == KHAOZ_CONSTRAINT_HINGE ? 1u : 0u);
    }

    static Axis drive_axis(uint32_t kind) {
        return kind == KHAOZ_CONSTRAINT_SLIDER ? Axis::TranslationX : Axis::RotationX;
    }

    static void configure(JPH::SixDOFConstraintSettings& settings, uint32_t kind, const JPH::SpringSettings& spring) {
        for (auto axis : {Axis::TranslationX, Axis::TranslationY, Axis::TranslationZ}) {
            settings.MakeFixedAxis(axis);
            settings.mLimitsSpringSettings[axis] = spring;
        }
        for (auto axis : position_axes(kind))
            settings.mMotorSettings[axis].mSpringSettings = spring;
    }

    static bool settings_match(const JPH::SixDOFConstraintSettings& settings, uint32_t kind,
                               const JPH::SpringSettings& spring) {
        if (!std::isfinite(spring.mFrequency) || spring.mFrequency <= 0 || !std::isfinite(spring.mDamping) ||
            spring.mDamping <= 0)
            return false;

        JPH::SixDOFConstraintSettings expected;
        configure(expected, kind, spring);
        if (kind == KHAOZ_CONSTRAINT_SLIDER) {
            const float lower = settings.mLimitMin[Axis::TranslationX], upper = settings.mLimitMax[Axis::TranslationX];
            if (!std::isfinite(lower) || !std::isfinite(upper) || lower > 0 || upper < 0)
                return false;
            expected.SetLimitedAxis(Axis::TranslationX, lower, upper);
        }

        const auto spring_values = [](const JPH::SpringSettings& value) {
            return std::tuple{value.mMode, value.mFrequency, value.mDamping};
        };
        const auto motor_spring = [spring_values](const JPH::MotorSettings& motor) {
            return spring_values(motor.mSpringSettings);
        };
        return std::ranges::equal(settings.mLimitMin, expected.mLimitMin) &&
               std::ranges::equal(settings.mLimitMax, expected.mLimitMax) &&
               std::ranges::equal(settings.mLimitsSpringSettings, expected.mLimitsSpringSettings,
                                  std::ranges::equal_to{}, spring_values, spring_values) &&
               std::ranges::equal(settings.mMotorSettings, expected.mMotorSettings, std::ranges::equal_to{},
                                  motor_spring, motor_spring);
    }

    static bool motor_states_match(const JPH::SixDOFConstraint& joint, const auto& constraint) {
        const auto position = position_axes(constraint.kind);
        for (int i = 0; i < Axis::Num; ++i) {
            const auto axis = static_cast<Axis>(i);
            JPH::EMotorState expected = std::ranges::find(position, axis) != position.end() ? JPH::EMotorState::Position
                                                                                            : JPH::EMotorState::Off;
            if (constraint.drive != KHAOZ_DRIVE_NONE && axis == drive_axis(constraint.kind))
                expected = JPH::EMotorState::Velocity;
            if (joint.GetMotorState(axis) != expected)
                return false;
        }
        return true;
    }
};

} // namespace khaoz::physics
