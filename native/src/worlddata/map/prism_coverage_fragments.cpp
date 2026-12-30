#include "prism_coverage_fragments.hpp"

#include "prism_coverage_work.hpp"

#include <algorithm>
#include <memory_resource>
#include <span>
#include <utility>

namespace khaoz::worlddata::map::prism_coverage {
namespace {

std::size_t limb_count(const wide_rational& value) {
    const auto parts = value.parts();
    return (parts.numerator.size() > 1 ? parts.numerator.size() : 0) +
           (parts.denominator.size() > 1 ? parts.denominator.size() : 0);
}

wide_rational take_limbs(const wide_rational& source, std::span<std::uint64_t>& available) {
    const auto count = limb_count(source);
    wide_rational result;
    if (source.copy_to(available.first(count), result) != exact_status::ok)
        throw paint::precision_error{};
    available = available.subspan(count);
    return result;
}

} // namespace

uncovered::fragment_storage::fragment_storage(workspace::charge ownership, polygon_view source, std::size_t count)
    : admitted(std::move(ownership)), limbs(count) {
    vertices.reserve(source.size());
    std::span available(limbs);
    for (const auto& point : source)
        vertices.push_back({take_limbs(point.x, available), take_limbs(point.z, available)});
}

uncovered::fragment_batch::fragment_batch(workspace& memory, std::size_t count) : admitted(memory), slots(count) {
    admitted.reserve(slots, row_bytes);
    rows.reserve(slots);
}

void uncovered::fragment_batch::append(fragment row) {
    if (rows.size() == slots) {
        admitted.reserve(2 * slots, row_bytes);
        rows.reserve(2 * slots);
        admitted.release(slots * row_bytes);
        slots *= 2;
    }
    rows.push_back(std::move(row));
}

uncovered::uncovered(polygon_view source, bounds extent, workspace& memory, fragment_counts counts)
    : memory_(memory), steps_(counts.steps), peak_(counts.peak), initial_{source, extent, {}} {
    peak_ = std::max(peak_, std::size_t{1});
}

bool uncovered::any() const noexcept { return batch_ ? !batch_->rows.empty() : !initial_.points.empty(); }

void uncovered::subtract(polygon_view parent, const bounds& extent) {
    auto fragments = batch_ ? std::span(batch_->rows) : std::span(&initial_, 1);
    if (fragments.empty())
        return;
    fragment_batch next(memory_, fragments.size());
    std::pmr::monotonic_buffer_resource scratch;
    arithmetic bounds_math(scratch);
    for (auto& remaining : fragments) {
        charge_work(steps_, 1, {fragment_budget, fragment_limit});
        if (!paint::overlaps(bounds_math, remaining.extent, extent)) {
            next.append(std::move(remaining));
            continue;
        }
        charge_work(steps_, parent.size() * (remaining.points.size() + parent.size() - 1),
                    {fragment_budget, fragment_limit});
        cut(remaining, parent, next);
    }
    peak_ = std::max(peak_, next.rows.size());
    batch_.emplace(std::move(next));
}

void uncovered::cut(const fragment& remaining, polygon_view parent, fragment_batch& next) {
    workspace::charge working(memory_);
    working.reserve(parent.size() * (remaining.points.size() + parent.size()), 2 * sizeof(wide_xz));
    std::pmr::monotonic_buffer_resource scratch;
    arithmetic math(scratch);
    std::pmr::vector<polygon> outputs(&scratch);
    prism_coverage::subtract(math, {remaining.points, parent}, outputs, scratch);
    for (const auto& output : outputs)
        next.append(own(output, math));
}

uncovered::fragment uncovered::own(polygon_view source, arithmetic& math) {
    std::size_t count = 0;
    for (const auto& point : source)
        count += limb_count(point.x) + limb_count(point.z);
    workspace::charge admitted(memory_);
    constexpr std::size_t storage_controls = 64;
    admitted.reserve(storage_controls + source.size() * sizeof(wide_xz), 1);
    admitted.reserve(count, sizeof(std::uint64_t));
    auto storage = std::make_unique<fragment_storage>(std::move(admitted), source, count);
    const polygon_view points(storage->vertices);
    return {points, paint::polygon_bounds(math, points), std::move(storage)};
}

} // namespace khaoz::worlddata::map::prism_coverage
