#pragma once

#include "recording_pass.hpp"

namespace khaoz::render {

class point_light_pass final : public recording_pass {
  public:
    point_light_pass() : recording_pass(recording_slot::before_opaque) {}

    pass_access access(const pass_context&) const override { return {}; }
    void prepare(pass_context& context) override;
    void record(pass_context& context) override;
    void abandon() noexcept override { lights_.abandon(); }

  private:
    gfx::owned_handle<gfx::object_kind::buffer> lights_;
    uint32_t capacity_{16};
};

} // namespace khaoz::render
