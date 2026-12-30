#include "water_exact.hpp"

#include "paint_clip.hpp"
#include "resource_pose.hpp"

#include <algorithm>
#include <array>

namespace khaoz::worlddata::map {

std::size_t water_exact_storage::limb_count(const wide_rational& value) noexcept {
    const auto parts = value.parts();
    return (parts.numerator.size() > 1 ? parts.numerator.size() : 0) +
           (parts.denominator.size() > 1 ? parts.denominator.size() : 0);
}

water_exact_storage::~water_exact_storage() {
    while (block_) {
        auto previous = std::move(block_->previous);
        block_ = std::move(previous);
    }
    if (work_)
        work_->release(charged_);
}

std::span<std::uint64_t> water_exact_storage::allocate(std::size_t count) {
    if (!work_)
        return {std::pmr::polymorphic_allocator<std::uint64_t>(&retained_).allocate(count), count};
    if (available_.size() < count) {
        constexpr std::size_t block_limbs = 512;
        constexpr std::uint64_t limb_bytes = 8;
        constexpr std::uint64_t block_header_bytes = 16;
        static_assert(sizeof(block) <= block_header_bytes);
        const auto words = std::max(block_limbs, count);
        const auto bytes = block_header_bytes + limb_bytes * words;
        work_->reserve(bytes);
        charged_ += bytes;
        auto next = std::make_unique<block>();
        next->limbs = std::make_unique_for_overwrite<std::uint64_t[]>(words);
        available_ = {next->limbs.get(), words};
        next->previous = std::move(block_);
        block_ = std::move(next);
    }
    const auto result = available_.first(count);
    available_ = available_.subspan(count);
    return result;
}

wide_rational water_exact_storage::keep(const wide_rational& value) {
    const auto count = limb_count(value);
    if (count == 0)
        return value;
    wide_rational result;
    if (value.copy_to(allocate(count), result) != exact_status::ok)
        throw paint::precision_error{};
    return result;
}

wide_xz water_exact_storage::keep(const wide_xz& point) { return {keep(point.x), keep(point.z)}; }

wide_point water_exact_storage::keep(const wide_point& point) { return {keep(point.x), keep(point.y), keep(point.z)}; }

wide_rational water_exact_storage::from_double(double value) {
    std::array<std::uint64_t, 17> limbs;
    wide_rational result;
    if (wide_rational::from_double(value, {limbs, {}}, result) != exact_status::ok)
        throw paint::precision_error{};
    return keep(result);
}

exact_xz water_drawing_point(const fp::FpScope& scope, const wide_xz& point) {
    exact_xz exact;
    if (point.try_narrow(exact) == exact_status::ok)
        return exact;
    const auto coordinate = [&](const wide_rational& value) {
        return paint::take(freeze_coordinate(scope, value.to_double(scope)));
    };
    return {coordinate(point.x), coordinate(point.z)};
}

} // namespace khaoz::worlddata::map
