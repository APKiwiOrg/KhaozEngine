#pragma once

#include "canvas_layer_layout.hpp"
#include "canvas_quads.hpp"

#include <compare>
#include <span>
#include <vector>

namespace khaoz::render::canvas {

struct image_key {
    khaoz_gpu_handle texture{};
    uint32_t sampler{};
    uint32_t repeat{};
    khaoz_gpu_handle mask{};
    uint32_t mask_sampler{};
    uint32_t layer{};
    // One-based page of letters, bound as the mask.
    uint32_t letters{};

    [[nodiscard]] bool pictured() const noexcept { return texture != 0 || layer != 0; }
    [[nodiscard]] bool masked() const noexcept { return mask != 0 || letters != 0; }
    // Takes the pictures of another row when both rows can share a draw.
    [[nodiscard]] bool join(const image_key& next) noexcept;
    auto operator<=>(const image_key&) const = default;
};

struct run {
    image_key image;
    uint32_t first_instance;
    uint32_t count;
    uint32_t first_image_row;
    uint32_t first_quad;
    uint32_t quad_count;
    bool short_path{};
    bool compact_path{};
};

struct pass {
    layer_size size{};
    uint32_t first_run{};
    uint32_t end_run{};
    uint32_t first_draw{KHAOZ_CANVAS_NO_ROW};
    uint32_t last_draw{KHAOZ_CANVAS_NO_ROW};

    [[nodiscard]] bool empty() const noexcept { return first_draw == KHAOZ_CANVAS_NO_ROW; }
};

class passes {
  public:
    void begin(layer_size host);
    [[nodiscard]] uint32_t add(layer_size size);
    void close(uint32_t index);
    void append(uint32_t target, const instance& item, image_key key, uint32_t source_row);
    void finish(quad_mode mode, canvas_quads::tables lookups);

    [[nodiscard]] std::span<const instance> instances() const noexcept { return instances_; }
    [[nodiscard]] std::span<const quad> quads() const noexcept { return quads_.pieces(); }
    [[nodiscard]] std::span<const run> runs() const noexcept { return runs_; }
    [[nodiscard]] std::span<const pass> targets() const noexcept { return passes_; }
    [[nodiscard]] std::span<const uint32_t> execution() const noexcept { return execution_; }

  private:
    struct draw {
        instance item;
        image_key image;
        uint32_t row;
        uint32_t next{KHAOZ_CANVAS_NO_ROW};
    };

    void batch(const draw& item, uint32_t first_run, quad_mode mode, canvas_quads::tables lookups);

    std::vector<draw> pending_;
    std::vector<pass> passes_;
    std::vector<uint32_t> execution_;
    std::vector<instance> instances_;
    std::vector<run> runs_;
    canvas_quads quads_;
};

} // namespace khaoz::render::canvas
