#pragma once

#include "frame_output_signature.hpp"
#include "gfx/recorder.hpp"
#include "program_table.hpp"

#include <exception>
#include <tuple>

namespace khaoz::render {

struct frame_outputs {
    std::array<gfx::color_attachment, 8> colors{};
    uint32_t count{};
    std::optional<gfx::depth_attachment> depth;
    uint32_t samples{};

    explicit frame_outputs(const khaoz_render_renderer_desc& desc);
    frame_outputs(const frame_target_layout& layout, std::span<const frame_target> attachments, bool has_depth);
    void apply(gfx::pipeline_desc& pipeline) const;
};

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

struct frame_pipeline_request {
    std::string_view id;
    std::string_view variant;
    frame_output_signature output;
};

class frame_pipeline {
  public:
    frame_pipeline(gfx::device gpu, program_table& programs, const resource_registry& resources,
                   frame_pipeline_request request, gfx::pipeline_desc description, gfx::layout_handle set_zero);

    void bind(const gfx::recorder& commands, std::span<const gfx::graphics_set_binding> sets) const;
    void abandon() noexcept;

    [[nodiscard]] gfx::layout_handle layout(uint32_t slot) const { return layouts_.at(slot); }
    [[nodiscard]] gfx::pipeline_handle pipeline() const noexcept { return pipeline_.borrow(); }

  private:
    std::vector<gfx::owned_handle<gfx::object_kind::resource_layout>> owned_layouts_;
    std::vector<gfx::layout_handle> layouts_;
    std::vector<uint32_t> empty_slots_;
    gfx::owned_handle<gfx::object_kind::pipeline> pipeline_;
};

class frame_pipeline_cache {
  public:
    [[nodiscard]] const frame_pipeline& ensure(gfx::device gpu, program_table& programs,
                                               const resource_registry& resources, frame_pipeline_request request,
                                               const gfx::pipeline_desc& description, gfx::layout_handle set_zero = {});
    void abandon() noexcept;

  private:
    struct key {
        std::string id;
        std::string variant;
        frame_output_signature output;
        uint32_t samples;
    };

    struct key_less {
        using is_transparent = void;
        using key_view = std::tuple<std::string_view, std::string_view, frame_output_signature, uint32_t>;

        static key_view view(const key& value) { return {value.id, value.variant, value.output, value.samples}; }
        bool operator()(const key& left, const key& right) const { return view(left) < view(right); }
        bool operator()(const key& left, const key_view& right) const { return view(left) < right; }
        bool operator()(const key_view& left, const key& right) const { return left < view(right); }
    };

    std::map<key, frame_pipeline, key_less> entries_;
};

gfx::pipeline_desc rigid_pipeline(const frame_outputs& outputs);
gfx::pipeline_desc starfield_pipeline(const frame_outputs& outputs);
gfx::pipeline_desc post_pipeline(const frame_outputs& outputs);
gfx::pipeline_desc line_pipeline(const frame_outputs& outputs);

} // namespace khaoz::render
