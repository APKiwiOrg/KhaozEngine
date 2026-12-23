#pragma once

#include "resource_registry.hpp"

#include <array>
#include <map>
#include <optional>
#include <string>
#include <utility>
#include <vector>

namespace khaoz::render {

class program_table {
  public:
    program_table(gfx::device device, resource_registry& resources, gfx::payload_kind format) noexcept
        : device_(device), resources_(resources), format_(format) {}

    khaoz_status register_programs(const khaoz_render_program_table* table, khaoz_render_program_result* results,
                                   uint32_t result_count, khaoz_render_program_refusal& refusal);
    khaoz_status resolve(const khaoz_render_program_key* key, resource_token& token,
                         khaoz_render_program_refusal& refusal);

    gfx::payload_kind declared_format() const noexcept { return format_; }
    [[nodiscard]] std::optional<std::span<const gfx::shader_binding>>
    graphics_bindings(std::string_view id, std::string_view variant = {}) const noexcept;
    [[nodiscard]] std::optional<std::span<const gfx::shader_binding>>
    compute_bindings(std::string_view id, std::string_view variant) const noexcept;

  private:
    struct stage {
        gfx::shader_stage kind;
        gfx::payload_kind format;
        std::vector<std::byte> bytes;
        std::string entry;
        bool precise;

        explicit stage(const khaoz_gpu_shader_payload& input);
        [[nodiscard]] gfx::shader_code code() const noexcept;
    };

    struct program {
        stage first;
        std::optional<stage> fragment;
        std::vector<gfx::shader_binding> bindings;
        std::array<uint32_t, 3> workgroup;
        resource_token token{};

        explicit program(const khaoz_render_program_record& input);
    };

    using key_view = std::pair<std::string_view, std::string_view>;
    using owned_key = std::pair<std::string, std::string>;

    struct key_less {
        using is_transparent = void;
        bool operator()(const key_view& left, const key_view& right) const noexcept { return left < right; }
    };

    khaoz_status create(program& entry, resource_token& token, khaoz_render_program_refusal& refusal) noexcept;

    gfx::device device_;
    resource_registry& resources_;
    gfx::payload_kind format_;
    std::map<owned_key, program, key_less> programs_;
};

} // namespace khaoz::render
