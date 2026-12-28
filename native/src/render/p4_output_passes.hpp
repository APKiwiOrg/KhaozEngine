#pragma once

#include "recording_pass.hpp"

namespace khaoz::render {

inline constexpr recording_target ms_scene_color{std::string_view{"scene.msaa.color"}};
inline constexpr recording_target ms_scene_normal{std::string_view{"scene.msaa.normal"}};
inline constexpr recording_target ms_scene_depth_color{std::string_view{"scene.msaa.depth-color"}};

enum class scene_resolve_stage : uint8_t { blob_depth, depth_normal, color };

class p4_scene_resolve final : public recording_pass {
  public:
    explicit p4_scene_resolve(scene_resolve_stage stage)
        : recording_pass(stage == scene_resolve_stage::blob_depth ? recording_slot::opaque
                                                                  : recording_slot::after_opaque,
                         stage == scene_resolve_stage::blob_depth ? timing_group::model : timing_group::transparents),
          stage_(stage) {}

    [[nodiscard]] pass_access access(const pass_context& context) const override;
    void prepare(pass_context&) override {}
    void record(record_context& context) override;
    void abandon() noexcept override {}

  private:
    scene_resolve_stage stage_;
};

class motion_vectors_view final : public recording_pass {
  public:
    motion_vectors_view() : recording_pass(recording_slot::after_blit, timing_group::post) {}
    [[nodiscard]] pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void abandon() noexcept override {}

  private:
    const frame_pipeline* pipeline_{};
    gfx::set_handle set_;
};

class p4_downsample final : public recording_pass {
  public:
    p4_downsample() : recording_pass(recording_slot::final_blit, timing_group::post) {}

    [[nodiscard]] pass_access access(const pass_context& context) const override;
    void prepare(pass_context&) override {}
    void record(record_context& context) override;
    void abandon() noexcept override {}
};

[[nodiscard]] frame_target final_post_source(const prepared_frame& frame) noexcept;
[[nodiscard]] std::span<const recording_target> post_source_access(const prepared_frame& frame) noexcept;

} // namespace khaoz::render
