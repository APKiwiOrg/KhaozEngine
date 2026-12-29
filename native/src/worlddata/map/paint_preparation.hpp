#pragma once

#include "ground_shape.hpp"
#include "membership_byte_request.hpp"
#include "paint_regions.hpp"
#include "refusal_error.hpp"
#include "scene_acquisition_admission.hpp"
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

    struct checkpoint {
        std::size_t bytes;
    };

    struct face_counts {
        std::size_t candidates;
        std::uint64_t edges;
    };

    explicit preparation_bytes(const paint_allowance& allowance)
        : limit_(allowance.prepared_bytes), remaining_(limit_), scene_faces_(allowance.scene_faces) {
        if (scene_faces_ && scene_faces_->shared)
            scene_workspace_.emplace(scene_faces_->shared->begin());
        reserve(allowance.previously_retained);
    }

    void reserve(std::size_t count, std::size_t stride = 1) {
        const auto bytes = reserve_local(count, stride);
        if (scene_workspace_)
            scene_workspace_->reserve(bytes);
    }

    void release(std::size_t bytes) noexcept {
        if (scene_workspace_)
            scene_workspace_->release(bytes);
        remaining_ += bytes;
    }

  private:
    std::size_t reserve_local(std::size_t count, std::size_t stride) {
        membership_byte_refusal capacity;
        if (!reserve_membership_bytes(count, stride, remaining_, &capacity)) {
            const auto maximum = static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max());
            const auto used = current();
            const auto request = capacity.value_or(membership_byte_request{});
            const auto actual =
                request.asked > maximum - std::min<std::uint64_t>(used, maximum) ? maximum : used + request.asked;
            reject(refusal(refusal_reason::work_capacity_exceeded)
                       .budget("MaxPreparedBytes")
                       .actual_count(static_cast<std::int64_t>(actual))
                       .limit(static_cast<std::int64_t>(std::min<std::uint64_t>(limit_, maximum))));
        }
        peak_ = std::max(peak_, current());
        return count * stride;
    }

  public:
    void complete(checkpoint start, std::size_t retained) {
        const auto workspace = current() - start.bytes;
        if (retained > workspace)
            reserve(retained - workspace);
        else
            release(workspace - retained);
    }

    [[nodiscard]] std::size_t current() const noexcept { return limit_ - remaining_; }
    [[nodiscard]] checkpoint mark() const noexcept { return {current()}; }
    [[nodiscard]] std::size_t peak() const noexcept { return peak_; }

    [[nodiscard]] static std::size_t subdivisions(const surface_patch& patch) noexcept {
        const auto& rect = patch.data().rectangle;
        return 16U * static_cast<std::size_t>(rect.width) * static_cast<std::size_t>(rect.depth);
    }

    void before_compile(const validated_ground& patch, const cell_mask& cells, std::size_t subdivision_bytes) {
        const auto faces = static_cast<std::size_t>(count_faces(patch, cells));
        const auto bytes = reserve_local(faces, 1280);
        if (scene_workspace_) {
            if (scene_faces_->counts_work)
                scene_workspace_->reserve_compilation(faces, bytes);
            else
                scene_workspace_->reserve(bytes);
        }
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

    [[nodiscard]] static std::size_t face_workspace(face_counts counts,
                                                    const space_refinement_limits& limits) noexcept {
        const auto edges = counts.edges;
        if (counts.candidates <= 1)
            return static_cast<std::size_t>(512U + 1024U * edges);
        const auto e = std::min(edges, std::uint64_t{1} << 30U);
        const auto cells = std::min(static_cast<std::uint64_t>(limits.faces) + 1, e * e + e + 1);
        const auto vertices = std::min(static_cast<std::uint64_t>(limits.vertices) + edges + 3, 4 * e * e + 4 * e + 3);
        return static_cast<std::size_t>(512U + 4U * (128U * cells + 64U * vertices) + 256U * edges);
    }

  private:
    std::size_t limit_;
    std::size_t remaining_;
    std::size_t peak_{};
    paint_face_work* scene_faces_;
    std::optional<scene_acquisition_admission::workspace> scene_workspace_;
};

} // namespace khaoz::worlddata::map::paint
