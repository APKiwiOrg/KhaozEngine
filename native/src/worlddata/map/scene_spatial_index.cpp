#include "scene_spatial_index.hpp"

#include "answer_errors.hpp"
#include "filled.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <iterator>

namespace khaoz::worlddata::map {

bool touches(scene_box left, scene_box right) noexcept {
    return left.min_x <= right.max_x && left.max_x >= right.min_x && left.min_z <= right.max_z &&
           left.max_z >= right.min_z;
}

namespace {

double centre(scene_box box, std::size_t axis) noexcept {
    return axis == 0 ? box.min_x / 2 + box.max_x / 2 : box.min_z / 2 + box.max_z / 2;
}

} // namespace

class scene_spatial_index::builder {
  public:
    builder(scene_spatial_index& output, std::span<const scene_resource* const> source, scene_row_bounds supplemental)
        : output_(output), source_(source), supplemental_(supplemental), scratch_(source.size()), side_(source.size()) {
        for (std::size_t axis = 0; axis < ordered_.size(); ++axis) {
            auto& rows = ordered_[axis];
            rows.resize(source.size());
            for (std::size_t i = 0; i < rows.size(); ++i)
                rows[i] = i;
            std::ranges::sort(rows, [&](std::size_t left, std::size_t right) {
                const auto a = centre(envelope(*source[left]), axis);
                const auto b = centre(envelope(*source[right]), axis);
                return a == b ? scene_key_less{}(source[left]->key, source[right]->key) : a < b;
            });
        }
    }

    void add(std::size_t first, std::size_t end) {
        const auto count = end - first;
        auto bounds = envelope(*source_[ordered_[0][first]]);
        for (auto index = first + 1; index < end; ++index)
            bounds = scene_union(bounds, envelope(*source_[ordered_[0][index]]));
        const auto index = output_.nodes_.size();
        output_.nodes_.push_back({bounds, output_.rows_.size(), count, 0});
        if (count <= 8) {
            for (auto row = first; row < end; ++row)
                output_.rows_.push_back(source_[ordered_[0][row]]);
            return;
        }
        const std::size_t axis = bounds.max_x - bounds.min_x >= bounds.max_z - bounds.min_z ? 0 : 1;
        const auto split = first + count / 2;
        auto& other = ordered_[1 - axis];
        for (auto row = first; row < end; ++row)
            side_[ordered_[axis][row]] = row >= split;
        auto left = first;
        auto right = split;
        for (auto row = first; row < end; ++row) {
            const auto value = other[row];
            scratch_[side_[value] ? right++ : left++] = value;
        }
        for (auto row = first; row < end; ++row)
            other[row] = scratch_[row];
        add(first, split);
        output_.nodes_[index].right = output_.nodes_.size();
        add(split, end);
    }

  private:
    scene_box envelope(const scene_resource& row) const {
        const auto bounds = filled(row.bounds);
        if (supplemental_.get)
            if (const auto extra = supplemental_.get(supplemental_.context, row))
                return scene_union(bounds, *extra);
        return bounds;
    }

    scene_spatial_index& output_;
    std::span<const scene_resource* const> source_;
    scene_row_bounds supplemental_;
    std::array<std::vector<std::size_t>, 2> ordered_;
    std::vector<std::size_t> scratch_;
    std::vector<std::uint8_t> side_;
};

void scene_spatial_index::build(std::span<const scene_resource* const> rows, scene_row_bounds supplemental) {
    const fp::FpScope scope;
    nodes_.clear();
    rows_.clear();
    std::vector<const scene_resource*> placed;
    placed.reserve(rows.size());
    std::ranges::copy_if(rows, std::back_inserter(placed), [](const auto* row) { return row->bounds.has_value(); });
    if (!placed.empty()) {
        rows_.reserve(placed.size());
        builder(*this, placed, supplemental).add(0, placed.size());
    }
}

std::vector<scene_dependency_key> scene_spatial_index::query(scene_box box, scene_row_filter filter,
                                                             std::size_t maximum, std::uint64_t& visits,
                                                             scene_row_bounds candidate) const {
    std::vector<scene_dependency_key> matches;
    if (!nodes_.empty())
        visit(0, box, filter, maximum, matches, visits, candidate);
    std::ranges::sort(matches, scene_key_less{});
    return matches;
}

void scene_spatial_index::visit(std::size_t index, scene_box box, scene_row_filter filter, std::size_t maximum,
                                std::vector<scene_dependency_key>& matches, std::uint64_t& visits,
                                scene_row_bounds candidate) const {
    ++visits;
    const auto& current = nodes_[index];
    if (!touches(box, current.bounds))
        return;
    if (current.right != 0) {
        visit(index + 1, box, filter, maximum, matches, visits, candidate);
        visit(current.right, box, filter, maximum, matches, visits, candidate);
        return;
    }
    for (const auto* row : std::span(rows_).subspan(current.start, current.count)) {
        const auto bounds = candidate.get ? candidate.get(candidate.context, *row) : row->bounds;
        if (bounds && touches(box, *bounds) && filter.accepts(filter.context, *row)) {
            if (matches.size() >= maximum)
                throw limit_reached(refusal(refusal_reason::work_capacity_exceeded)
                                        .budget("MaxSelectedResources")
                                        .actual_count(static_cast<std::int64_t>(matches.size()) + 1)
                                        .limit(static_cast<std::int64_t>(maximum)));
            matches.push_back(row->key);
        }
    }
}

} // namespace khaoz::worlddata::map
