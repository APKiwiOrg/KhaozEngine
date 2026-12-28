#pragma once

#include "recording_pass.hpp"

namespace khaoz::render {

class point_shadow_pass;

class point_light_pass final : public recording_pass {
  public:
    explicit point_light_pass(const point_shadow_pass* shadows = nullptr)
        : recording_pass(recording_slot::before_opaque, timing_group::model), shadows_(shadows) {}

    pass_access access(const pass_context&) const override { return {}; }
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void abandon() noexcept override { lights_.abandon(); }

  private:
    const point_shadow_pass* shadows_;
    gfx::owned_handle<gfx::object_kind::buffer> lights_;
    uint32_t capacity_{16};
};

} // namespace khaoz::render
