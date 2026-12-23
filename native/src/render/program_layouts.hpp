#pragma once

#include "program_table.hpp"

#include <compare>
#include <exception>

namespace khaoz::render {

class frame_program_failure final : public std::exception {
  public:
    frame_program_failure(khaoz_status status, const khaoz_render_program_refusal& refusal) noexcept
        : status(status), refusal(refusal) {}
    explicit frame_program_failure(khaoz_render_reason reason) noexcept : status(KHAOZ_ERROR_UNSUPPORTED) {
        refusal.render.reason = reason;
    }

    [[nodiscard]] const char* what() const noexcept override {
        return "The renderer could not resolve a frame program";
    }

    const khaoz_status status;
    khaoz_render_program_refusal refusal{};
};

[[nodiscard]] resource_token program_token(program_table& programs, std::string_view id, std::string_view variant);

// A uniform whose offset each draw supplies when it binds the set.
struct dynamic_uniform {
    uint32_t set;
    uint32_t binding;

    auto operator<=>(const dynamic_uniform&) const = default;
};

// Refuses names that repeat, run out of order or are no uniform of the program.
void require_dynamic_uniforms(std::span<const gfx::shader_binding> bindings, std::span<const dynamic_uniform> names);

// The set layouts of a registered program in slot order, built from its reflected bindings and its checked names.
class program_layouts {
  public:
    program_layouts() = default;
    program_layouts(gfx::device gpu, std::span<const gfx::shader_binding> bindings,
                    std::span<const dynamic_uniform> dynamic = {}, gfx::layout_handle set_zero = {});
    void abandon() noexcept;

    [[nodiscard]] gfx::layout_handle at(uint32_t slot) const;
    [[nodiscard]] std::span<const gfx::layout_handle> handles() const noexcept { return handles_; }
    [[nodiscard]] std::span<const uint32_t> empty_slots() const noexcept { return empty_slots_; }

  private:
    std::vector<gfx::owned_handle<gfx::object_kind::resource_layout>> owned_;
    std::vector<gfx::layout_handle> handles_;
    std::vector<uint32_t> empty_slots_;
};

} // namespace khaoz::render
