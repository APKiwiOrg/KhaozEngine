#pragma once

#include "ground_shape.hpp"
#include "membership_byte_request.hpp"
#include "paint_regions.hpp"
#include "refusal_error.hpp"
#include "space_effective_view.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <limits>

namespace khaoz::worlddata::map::paint {

class preparation_bytes {
  public:
    static constexpr std::size_t bounds_row = 128;
    static constexpr std::size_t target_copies = 464;
    static constexpr std::size_t source_polygon_workspace = 384;

    explicit preparation_bytes(std::size_t limit, std::size_t previous, paint_face_work* scene_faces)
        : limit_(limit), remaining_(limit), scene_faces_(scene_faces) {
        reserve(previous);
    }

    void reserve(std::size_t count, std::size_t stride = 1) {
        membership_byte_refusal capacity;
        if (!reserve_membership_bytes(count, stride, remaining_, &capacity)) {
            const auto maximum = static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max());
            const auto used = current();
            const auto actual =
                capacity->asked > maximum - std::min<std::uint64_t>(used, maximum) ? maximum : used + capacity->asked;
            reject(refusal(refusal_reason::work_capacity_exceeded)
                       .budget("MaxPreparedBytes")
                       .actual_count(static_cast<std::int64_t>(actual))
                       .limit(static_cast<std::int64_t>(std::min<std::uint64_t>(limit_, maximum))));
        }
        peak_ = std::max(peak_, current());
    }

    void release(std::size_t bytes) noexcept { remaining_ += bytes; }

    void complete(std::size_t start, std::size_t retained) {
        const auto workspace = current() - start;
        if (retained > workspace)
            reserve(retained - workspace);
        else
            release(workspace - retained);
    }

    [[nodiscard]] std::size_t current() const noexcept { return limit_ - remaining_; }
    [[nodiscard]] std::size_t peak() const noexcept { return peak_; }

    [[nodiscard]] static std::size_t subdivisions(const surface_patch& patch) noexcept {
        const auto& rect = patch.data().rectangle;
        return 16U * static_cast<std::size_t>(rect.width) * static_cast<std::size_t>(rect.depth);
    }

    void before_compile(const validated_ground& patch, const cell_mask& cells, std::size_t subdivision_bytes) {
        const auto faces = static_cast<std::size_t>(count_faces(patch, cells));
        reserve(faces, 1280);
        if (scene_faces_) {
            const auto total = scene_faces_->admitted + faces;
            if (total > scene_faces_->limit)
                reject(refusal(refusal_reason::work_capacity_exceeded)
                           .budget("MaxPreparedFaces")
                           .actual_count(static_cast<std::int64_t>(total))
                           .limit(static_cast<std::int64_t>(scene_faces_->limit)));
            scene_faces_->admitted = total;
        }
        reserve(subdivision_bytes);
        release(subdivision_bytes);
    }

    [[nodiscard]] static std::size_t compiled(const ground_shape_view& shape) noexcept {
        return 92U * shape.addresses.size() + 80U * shape.faces.size() + 56U * shape.paint.size() +
               24U * shape.fallback.size();
    }

    [[nodiscard]] static std::size_t source_polygon(std::size_t vertices) noexcept { return 128U + 64U * vertices; }
    [[nodiscard]] static std::size_t region(std::size_t vertices) noexcept { return 128U + 48U * vertices; }

    [[nodiscard]] static std::size_t face_workspace(std::size_t candidates, std::uint64_t edges,
                                                    const space_refinement_limits& limits) noexcept {
        if (candidates <= 1)
            return static_cast<std::size_t>(512U + 1024U * edges);
        const auto e = std::min(edges, std::uint64_t{1} << 30);
        const auto cells = std::min(static_cast<std::uint64_t>(limits.faces) + 1, e * e + e + 1);
        const auto vertices = std::min(static_cast<std::uint64_t>(limits.vertices) + edges + 3, 4 * e * e + 4 * e + 3);
        return static_cast<std::size_t>(512U + 4U * (128U * cells + 64U * vertices) + 256U * edges);
    }

  private:
    std::size_t limit_;
    std::size_t remaining_;
    std::size_t peak_{};
    paint_face_work* scene_faces_;
};

} // namespace khaoz::worlddata::map::paint
