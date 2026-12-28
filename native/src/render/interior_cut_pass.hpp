#pragma once

#include "recording_pass.hpp"

namespace khaoz::render {

class rigid_binding_table;

// Owns the interior row of set 0. It holds the field of the frame, or the texel that cuts nothing.
class interior_cut_pass final : public recording_pass {
  public:
    static constexpr uint32_t row = 14;

    interior_cut_pass() : recording_pass(recording_slot::frame_begin, timing_group::model) {}

    [[nodiscard]] pass_access access(const pass_context&) const override { return {}; }
    void prepare(pass_context& context) override;
    void record(record_context&) override {}
    void publish() noexcept override { rows_ = nullptr; }
    void discard() noexcept override;
    void abandon() noexcept override {}

    // Steps with every field that takes the row, so a kept shadow can tell that another field cut its casters.
    [[nodiscard]] uint64_t version() const noexcept { return version_; }

  private:
    // The table whose row this record changed, and the row to put back when the record is refused.
    rigid_binding_table* rows_{};
    gfx::resource_binding recorded_row_{};
    uint64_t version_{};
};

// The set of a pass outside set 0 that reads the interior row.
[[nodiscard]] gfx::set_handle interior_cut_set(pass_context& context, std::string_view name, gfx::layout_handle layout);

} // namespace khaoz::render
