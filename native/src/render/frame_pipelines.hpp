#pragma once

#include "frame_output_signature.hpp"
#include "gfx/recorder.hpp"
#include "program_layouts.hpp"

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

struct frame_pipeline_request {
    std::string_view id;
    std::string_view variant;
    std::span<const dynamic_uniform> dynamic{};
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
    program_layouts layouts_;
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
        [[nodiscard]] bool matches(const frame_pipeline_request& request, const gfx::pipeline_desc& description,
                                   gfx::layout_handle set_zero) const;

        std::string variant;
        std::vector<dynamic_uniform> dynamic;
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
