#pragma once

#include "program_layouts.hpp"

namespace khaoz::render {

class compute_pipeline {
  public:
    compute_pipeline(gfx::device gpu, program_table& programs, const resource_registry& resources, std::string_view id,
                     std::string_view variant);
    void abandon() noexcept;

    [[nodiscard]] gfx::layout_handle layout(uint32_t slot) const { return layouts_.at(slot); }
    [[nodiscard]] gfx::compute_pipeline_handle pipeline() const noexcept { return pipeline_.borrow(); }

  private:
    program_layouts layouts_;
    gfx::owned_handle<gfx::object_kind::compute_pipeline> pipeline_;
};

} // namespace khaoz::render
