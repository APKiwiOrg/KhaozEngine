#include "paint_clip.hpp"
#include "terrain_byte_sizes.hpp"

#include "polygon_half_plane.hpp"

#include <algorithm>
#include <array>
#include <set>

namespace khaoz::worlddata::map::paint {
namespace {

void require_exact(exact_status status) {
    if (status != exact_status::ok)
        throw precision_error{};
}

std::size_t longest(const wide_rational& a, const wide_rational& b) noexcept {
    const auto left = a.parts();
    const auto right = b.parts();
    return std::max({left.numerator.size(), left.denominator.size(), right.numerator.size(), right.denominator.size()});
}

} // namespace

arithmetic::arithmetic(std::pmr::memory_resource& memory, const scene_acquisition_admission::workspace* admission)
    : limbs_(&memory), compare_(&memory), scratch_(&memory) {
    if (admission != nullptr) {
        workspace_.emplace(admission->subscope());
        counted_limbs_.emplace(&memory);
    }
}

std::span<std::uint64_t> arithmetic::limbs(std::size_t count) {
    if (!workspace_ || !counted_limbs_)
        return {std::pmr::polymorphic_allocator<std::uint64_t>(&limbs_).allocate(count), count};
    namespace charge = terrain_byte_sizes;
    static_assert(!membership_byte_sizes::release_container_layout ||
                  sizeof(std::pmr::vector<std::uint64_t>) <= charge::vector);
    workspace_->reserve(charge::vector + 2U * charge::reference + charge::limb * count);
    auto& block = counted_limbs_->emplace_front();
    block.resize(count);
    return block;
}

void arithmetic::grow(std::pmr::vector<std::uint64_t>& rows, std::size_t& capacity, std::size_t count) {
    if (workspace_ && count > capacity) {
        namespace charge = terrain_byte_sizes;
        workspace_->reserve(charge::limb * count);
        rows.reserve(count);
        workspace_->release(charge::limb * capacity);
        capacity = count;
    }
    rows.resize(count);
}

wide_rational arithmetic::apply(operation run, const wide_rational& a, const wide_rational& b) {
    const auto size = longest(a, b);
    const auto required = wide_rational_storage::scratch_limbs(size);
    std::array<std::uint64_t, 136> short_scratch;
    auto scratch = std::span(short_scratch).first(std::min(required, short_scratch.size()));
    if (required > scratch.size()) {
        grow(scratch_, scratch_capacity_, required);
        scratch = scratch_;
    }
    std::array<std::uint64_t, 17> small_output;
    wide_rational value;
    auto status = (a.*run)(b, {small_output, scratch}, value);
    if (status == exact_status::capacity) {
        const auto count = wide_rational_storage::result_limbs(size);
        const auto kept = limbs(count);
        require_exact((a.*run)(b, {kept, scratch}, value));
        return value;
    }
    require_exact(status);
    const auto parts = value.parts();
    const auto n = parts.numerator.size();
    const auto d = parts.denominator.size();
    if (n <= 1 && d <= 1)
        return value;
    const auto count = (n > 1 ? n : 0) + (d > 1 ? d : 0);
    const auto kept = limbs(count);
    const auto keep_scratch = wide_rational_storage::scratch_limbs(std::max(n, d));
    if (keep_scratch > scratch.size()) {
        grow(scratch_, scratch_capacity_, keep_scratch);
        scratch = scratch_;
    }
    require_exact(wide_rational::make(parts, {kept, scratch}, value));
    return value;
}

wide_rational arithmetic::add(const wide_rational& a, const wide_rational& b) {
    return apply(&wide_rational::add, a, b);
}

wide_rational arithmetic::subtract(const wide_rational& a, const wide_rational& b) {
    return apply(&wide_rational::subtract, a, b);
}

wide_rational arithmetic::multiply(const wide_rational& a, const wide_rational& b) {
    return apply(&wide_rational::multiply, a, b);
}

wide_rational arithmetic::divide(const wide_rational& a, const wide_rational& b) {
    return apply(&wide_rational::divide_by, a, b);
}

int arithmetic::compare(const wide_rational& a, const wide_rational& b) {
    std::array<std::uint64_t, 16> short_scratch;
    int order{};
    const auto status = a.compare(b, short_scratch, order);
    if (status == exact_status::capacity) {
        grow(compare_, compare_capacity_, wide_rational_storage::scratch_limbs(longest(a, b), true));
        require_exact(a.compare(b, compare_, order));
    } else {
        require_exact(status);
    }
    return order;
}

int arithmetic::compare(const wide_xz& a, const wide_xz& b) {
    std::array<std::uint64_t, 16> short_scratch;
    int order{};
    const auto status = a.compare(b, short_scratch, order);
    if (status == exact_status::capacity) {
        grow(compare_, compare_capacity_,
             wide_rational_storage::scratch_limbs(std::max(longest(a.x, b.x), longest(a.z, b.z)), true));
        require_exact(a.compare(b, compare_, order));
    } else {
        require_exact(status);
    }
    return order;
}

wide_rational arithmetic::cross(wide_xz a, wide_xz b, wide_xz c) {
    const auto left = multiply(subtract(b.x, a.x), subtract(c.z, a.z));
    const auto right = multiply(subtract(b.z, a.z), subtract(c.x, a.x));
    return subtract(left, right);
}

void distinct(arithmetic& math, polygon& points) {
    const auto before = [&](const wide_xz& a, const wide_xz& b) { return math.compare(a, b) < 0; };
    if (points.size() <= 8) {
        for (std::size_t i = 0; i < points.size(); ++i) {
            const auto rest = points.begin() + static_cast<std::ptrdiff_t>(i + 1);
            points.erase(std::remove(rest, points.end(), points[i]), points.end());
        }
        return;
    }
    std::pmr::set<wide_xz, decltype(before)> seen(before, points.get_allocator());
    points.erase(std::remove_if(points.begin(), points.end(), [&](const auto& p) { return !seen.insert(p).second; }),
                 points.end());
}

int area_sign(arithmetic& math, std::span<const wide_xz> points) {
    wide_rational sum;
    for (std::size_t i = 1; i + 1 < points.size(); ++i)
        sum = math.add(sum, math.cross(points.front(), points[i], points[i + 1]));
    return sum.sign();
}

void normalize(arithmetic& math, polygon& points) {
    distinct(math, points);
    if (area_sign(math, points) < 0)
        std::ranges::reverse(points);
    const auto first =
        std::ranges::min_element(points, [&](const auto& a, const auto& b) { return math.compare(a, b) < 0; });
    std::rotate(points.begin(), first, points.end());
}

bounds polygon_bounds(arithmetic& math, std::span<const wide_xz> points) {
    bounds box{points.front(), points.front()};
    for (const auto& point : points.subspan(1)) {
        if (math.compare(point.x, box.minimum.x) < 0)
            box.minimum.x = point.x;
        if (math.compare(point.z, box.minimum.z) < 0)
            box.minimum.z = point.z;
        if (math.compare(point.x, box.maximum.x) > 0)
            box.maximum.x = point.x;
        if (math.compare(point.z, box.maximum.z) > 0)
            box.maximum.z = point.z;
    }
    return box;
}

bool overlaps(arithmetic& math, const bounds& a, const bounds& b) {
    return math.compare(a.minimum.x, b.maximum.x) < 0 && math.compare(b.minimum.x, a.maximum.x) < 0 &&
           math.compare(a.minimum.z, b.maximum.z) < 0 && math.compare(b.minimum.z, a.maximum.z) < 0;
}

polygon half_plane(arithmetic& math, std::span<const wide_xz> source, wide_xz a, wide_xz b, int winding,
                   std::pmr::memory_resource& memory) {
    polygon output(&memory);
    const auto side = [&](wide_xz point, wide_rational& distance) {
        distance = math.cross(a, b, point);
        return true;
    };
    const auto keep = [&](wide_xz point) {
        output.push_back(point);
        return true;
    };
    const auto crossing = [&](wide_xz previous, wide_xz current, const wide_rational& from, const wide_rational& to) {
        const auto t = math.divide(from, math.subtract(from, to));
        return keep({math.add(previous.x, math.multiply(math.subtract(current.x, previous.x), t)),
                     math.add(previous.z, math.multiply(math.subtract(current.z, previous.z), t))});
    };
    (void)clip_polygon_side<wide_xz, wide_rational>(source, winding, side, crossing, keep);
    distinct(math, output);
    return output;
}

polygon intersect(arithmetic& math, intersection input, std::pmr::memory_resource& memory) {
    polygon output(input.source.begin(), input.source.end(), &memory);
    const auto clip = input.clip;
    for (std::size_t i = 0; i < clip.size() && !output.empty(); ++i)
        output = half_plane(math, output, clip[i], clip[(i + 1) % clip.size()], 1, memory);
    return output;
}

exact_point lift(arithmetic& math, const surface_triangle& triangle, wide_xz point) {
    const auto a = wide_point::from(triangle[0]);
    const auto b = wide_point::from(triangle[1]);
    const auto c = wide_point::from(triangle[2]);
    const auto area = math.cross(a.xz(), b.xz(), c.xz());
    const auto y = math.add(
        math.add(a.y, math.multiply(math.subtract(b.y, a.y), math.divide(math.cross(a.xz(), point, c.xz()), area))),
        math.multiply(math.subtract(c.y, a.y), math.divide(math.cross(a.xz(), b.xz(), point), area)));
    exact_point output;
    require_exact(point.x.try_narrow(output.x));
    require_exact(y.try_narrow(output.y));
    require_exact(point.z.try_narrow(output.z));
    return output;
}

} // namespace khaoz::worlddata::map::paint
