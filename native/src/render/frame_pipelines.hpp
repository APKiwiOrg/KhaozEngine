#pragma once

#include "frame_output_signature.hpp"
#include "gfx/recorder.hpp"
#include "program_table.hpp"

#include <exception>
#include <list>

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
};

class frame_pipeline {
  public:
    frame_pipeline(gfx::device gpu, program_table& programs, const resource_registry& resources,
                   frame_pipeline_request request, gfx::pipeline_desc description, gfx::layout_handle set_zero);

    void bind(const gfx::recorder& commands, std::span<const gfx::graphics_set_binding> sets) const;
    void abandon() noexcept;

    [[nodiscard]] gfx::layout_handle layout(uint32_t slot) const {
        if (slot >= layouts_.size())
            throw frame_program_failure{KHAOZ_RENDER_REASON_PROGRAM_MALFORMED};
        return layouts_[slot];
    }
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
    struct entry {
        entry(gfx::device gpu, program_table& programs, const resource_registry& resources,
              frame_pipeline_request request, const gfx::pipeline_desc& description, gfx::layout_handle set_zero);
        [[nodiscard]] bool matches(std::string_view variant, const gfx::pipeline_desc& description,
                                   gfx::layout_handle set_zero) const;

        std::string variant;
        std::vector<gfx::vertex_stream> streams;
        std::vector<gfx::vertex_attribute> attributes;
        std::vector<gfx::color_attachment> colors;
        gfx::pipeline_desc description;
        gfx::layout_handle set_zero;
        frame_pipeline pipeline;
    };

    std::map<std::string, std::list<entry>, std::less<>> entries_;
};

} // namespace khaoz::render
