#include "paint_clip.hpp"
#include "terrain_byte_sizes.hpp"

#include <algorithm>
#include <array>
#include <iterator>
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

constexpr auto limb_block = terrain_byte_sizes::vector + 2U * terrain_byte_sizes::reference;

} // namespace

arithmetic::limb_scope::limb_scope(arithmetic& owner) noexcept : owner_(owner) {
    if (owner_.counted_limbs_)
        start_ = owner_.counted_limbs_->begin();
}

arithmetic::limb_scope::~limb_scope() { prune({}); }

void arithmetic::limb_scope::keep(std::initializer_list<const wide_rational*> values) noexcept {
    prune(values);
    keep_all();
}

void arithmetic::limb_scope::keep_all() noexcept {
    if (owner_.counted_limbs_)
        start_ = owner_.counted_limbs_->begin();
}

void arithmetic::limb_scope::prune(std::initializer_list<const wide_rational*> values) noexcept {
    if (!owner_.counted_limbs_ || !owner_.workspace_)
        return;
    auto& blocks = *owner_.counted_limbs_;
    auto before = blocks.before_begin();
    while (std::next(before) != start_) {
        const auto block = std::next(before);
        const auto live = [&](const wide_rational* value) {
            const auto parts = value->parts();
            return block->data() == (parts.numerator.size() > 1 ? parts.numerator.data() : parts.denominator.data());
        };
        if (std::ranges::any_of(values, live)) {
            before = block;
        } else {
            const auto bytes = limb_block + terrain_byte_sizes::limb * block->size();
            blocks.erase_after(before);
            owner_.workspace_->release(bytes);
        }
    }
}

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
    workspace_->reserve(limb_block + charge::limb * count);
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
    return copy(value);
}

const scene_acquisition_admission::workspace* arithmetic::workspace() const noexcept {
    return workspace_ ? &*workspace_ : nullptr;
}

wide_rational arithmetic::copy(const wide_rational& value) {
    const auto parts = value.parts();
    const auto n = parts.numerator.size();
    const auto d = parts.denominator.size();
    if (n <= 1 && d <= 1)
        return value;
    const auto kept = limbs((n > 1 ? n : 0) + (d > 1 ? d : 0));
    std::array<std::uint64_t, 136> small_scratch;
    const auto required = wide_rational_storage::scratch_limbs(std::max(n, d));
    auto scratch = std::span(small_scratch).first(std::min(required, small_scratch.size()));
    if (required > scratch.size()) {
        grow(scratch_, scratch_capacity_, required);
        scratch = scratch_;
    }
    wide_rational result;
    require_exact(wide_rational::make(parts, {kept, scratch}, result));
    return result;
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
    limb_scope scratch(*this);
    const auto left = multiply(subtract(b.x, a.x), subtract(c.z, a.z));
    const auto right = multiply(subtract(b.z, a.z), subtract(c.x, a.x));
    const auto result = subtract(left, right);
    scratch.keep({&result});
    return result;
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
    arithmetic::limb_scope scratch(math);
    wide_rational sum;
    for (std::size_t i = 1; i + 1 < points.size(); ++i) {
        sum = math.add(sum, math.cross(points.front(), points[i], points[i + 1]));
        scratch.prune({&sum});
    }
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
                   std::pmr::memory_resource& memory, bool own_vertices) {
    polygon output(&memory);
    if (source.empty())
        return output;
    if (own_vertices)
        output.reserve(source.size() + 1);
    std::optional<arithmetic> counted_distances;
    if (math.workspace())
        counted_distances.emplace(memory, math.workspace());
    auto& distances = counted_distances ? *counted_distances : math;
    arithmetic::limb_scope distance_scratch(distances);
    auto previous = source.back();
    auto previous_distance = distances.cross(a, b, previous);
    const auto is_inside = [&](const wide_rational& distance) { return winding * distance.sign() >= 0; };
    for (const auto& current : source) {
        const auto distance = distances.cross(a, b, current);
        if (is_inside(distance) != is_inside(previous_distance)) {
            arithmetic::limb_scope crossing_scratch(math);
            const auto t = math.divide(previous_distance, math.subtract(previous_distance, distance));
            const wide_xz point{math.add(previous.x, math.multiply(math.subtract(current.x, previous.x), t)),
                                math.add(previous.z, math.multiply(math.subtract(current.z, previous.z), t))};
            crossing_scratch.keep({&point.x, &point.z});
            output.push_back(point);
        }
        if (is_inside(distance))
            output.push_back(own_vertices ? wide_xz{math.copy(current.x), math.copy(current.z)} : current);
        previous = current;
        previous_distance = distance;
        distance_scratch.prune({&previous_distance});
    }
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
    arithmetic::limb_scope scratch(math);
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
