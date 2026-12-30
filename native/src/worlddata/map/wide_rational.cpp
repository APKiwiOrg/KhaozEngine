#include "wide_rational.hpp"

#include <algorithm>
#include <array>
#include <cstdlib>

namespace khaoz::worlddata::map {

namespace {
using wide_detail::mutable_words;
using wide_detail::words;

uint128 narrow_parts(words value) noexcept { return {value.size() == 2 ? value[1] : 0, value.empty() ? 0 : value[0]}; }

int ordering(std::strong_ordering order) noexcept { return (order > 0) - (order < 0); }
} // namespace

wide_rational::part wide_rational::part::borrowed(words value) noexcept {
    if (value.size() <= 1)
        return part{value.empty() ? 0 : value.front()};
    part result;
    result.large_ = value.data();
    result.length_ = value.size();
    return result;
}

wide_rational wide_rational::short_fraction(inline_fraction parts) noexcept {
    wide_rational result;
    result.sign_ = parts.sign;
    result.numerator_ = part{parts.numerator};
    result.denominator_ = part{parts.denominator};
    return result;
}

wide_rational wide_rational::from(exact_value value) noexcept {
    return short_fraction(
        {value.sign(), magnitude(value.numerator()), static_cast<std::uint64_t>(value.denominator())});
}

wide_rational wide_rational::from(std::int64_t value) noexcept {
    return short_fraction({(value > 0) - (value < 0), magnitude(value), 1});
}

exact_status wide_rational::publish(wide_fraction_parts parts, mutable_words result, wide_rational& out) noexcept {
    if (parts.numerator.empty()) {
        out = {};
        return exact_status::ok;
    }
    const auto n_words = parts.numerator.size() > 1 ? parts.numerator.size() : 0;
    const auto d_words = parts.denominator.size() > 1 ? parts.denominator.size() : 0;
    if (n_words > result.size() || d_words > result.size() - n_words)
        return exact_status::capacity;
    if (n_words != 0) {
        std::copy(parts.numerator.begin(), parts.numerator.end(), result.begin());
        parts.numerator = result.first(n_words);
    }
    if (d_words != 0) {
        std::copy(parts.denominator.begin(), parts.denominator.end(),
                  result.begin() + static_cast<std::ptrdiff_t>(n_words));
        parts.denominator = result.subspan(n_words, d_words);
    }
    const auto numerator = part::borrowed(parts.numerator);
    const auto denominator = part::borrowed(parts.denominator);
    out.sign_ = parts.sign;
    out.numerator_ = numerator;
    out.denominator_ = denominator;
    return exact_status::ok;
}

exact_status wide_rational::reduce_short(int sign, uint128 numerator, uint128 denominator, mutable_words storage,
                                         wide_rational& out) noexcept {
    if (!numerator) {
        out = {};
        return exact_status::ok;
    }
    const auto one = uint128::from(1);
    if (denominator != one) {
        const auto common = gcd(numerator, denominator);
        if (common != one) {
            numerator = divide(numerator, common).quotient;
            denominator = divide(denominator, common).quotient;
        }
    }
    if (numerator.high == 0 && denominator.high == 0) {
        out = short_fraction({sign, numerator.low, denominator.low});
        return exact_status::ok;
    }
    const std::array n{numerator.low, numerator.high}, d{denominator.low, denominator.high};
    return publish({sign, wide_detail::trim(n), wide_detail::trim(d)}, storage, out);
}

exact_status wide_rational::reduce(wide_fraction_parts parts, wide_detail::scratch& memory,
                                   wide_rational_storage storage, wide_rational& out) noexcept {
    if (memory.exhausted())
        return exact_status::capacity;
    if (parts.numerator.size() <= 2 && parts.denominator.size() <= 2)
        return reduce_short(parts.sign, narrow_parts(parts.numerator), narrow_parts(parts.denominator), storage.result,
                            out);
    if (parts.numerator.empty() || wide_detail::compare(parts.denominator, wide_detail::unit) == 0)
        return publish(parts, storage.result, out);
    const auto common = wide_detail::gcd(memory, parts.numerator, parts.denominator);
    if (memory.exhausted())
        return exact_status::capacity;
    const auto numerator = wide_detail::divide_exact(memory, parts.numerator, common);
    const auto denominator = wide_detail::divide_exact(memory, parts.denominator, common);
    if (memory.exhausted())
        return exact_status::capacity;
    return publish({parts.sign, numerator, denominator}, storage.result, out);
}

exact_status wide_rational::make(wide_fraction_parts parts, wide_rational_storage storage,
                                 wide_rational& out) noexcept {
    parts.numerator = wide_detail::trim(parts.numerator);
    parts.denominator = wide_detail::trim(parts.denominator);
    if (parts.denominator.empty())
        return exact_status::zero_denominator;
    if (!parts.numerator.empty() && parts.sign != 1 && parts.sign != -1)
        std::abort();
    wide_detail::scratch memory(storage.scratch);
    return reduce(parts, memory, storage, out);
}

exact_status wide_rational::copy_to(mutable_words storage, wide_rational& out) const noexcept {
    return publish(parts(), storage, out);
}

wide_rational wide_rational::negate() const noexcept {
    auto result = *this;
    result.sign_ = -result.sign_;
    return result;
}

wide_rational wide_rational::absolute() const noexcept { return sign_ < 0 ? negate() : *this; }

bool wide_rational::operator==(const wide_rational& other) const noexcept {
    return sign_ == other.sign_ && wide_detail::compare(numerator_.view(), other.numerator_.view()) == 0 &&
           wide_detail::compare(denominator_.view(), other.denominator_.view()) == 0;
}

exact_status wide_rational::compare(const wide_rational& other, mutable_words scratch, int& order) const noexcept {
    if (sign_ != other.sign_) {
        order = (sign_ > other.sign_) - (sign_ < other.sign_);
        return exact_status::ok;
    }
    if (is_inline() && other.is_inline()) {
        const auto lm = numerator_.small(), rm = other.numerator_.small();
        const auto ld = denominator_.small(), rd = other.denominator_.small();
        order = sign_ * ordering(ld == rd ? lm <=> rm : product(lm, rd) <=> product(rm, ld));
        return exact_status::ok;
    }
    if (wide_detail::compare(denominator_.view(), other.denominator_.view()) == 0) {
        order = sign_ * wide_detail::compare(numerator_.view(), other.numerator_.view());
        return exact_status::ok;
    }
    wide_detail::scratch memory(scratch);
    const auto a = wide_detail::multiply(memory, numerator_.view(), other.denominator_.view());
    const auto b = wide_detail::multiply(memory, other.numerator_.view(), denominator_.view());
    if (memory.exhausted())
        return exact_status::capacity;
    order = sign_ * wide_detail::compare(a, b);
    return exact_status::ok;
}

exact_status wide_rational::minimum(const wide_rational& other, mutable_words scratch,
                                    wide_rational& out) const noexcept {
    int order = 0;
    const auto status = compare(other, scratch, order);
    if (status == exact_status::ok)
        out = order <= 0 ? *this : other;
    return status;
}

exact_status wide_rational::maximum(const wide_rational& other, mutable_words scratch,
                                    wide_rational& out) const noexcept {
    int order = 0;
    const auto status = compare(other, scratch, order);
    if (status == exact_status::ok)
        out = order >= 0 ? *this : other;
    return status;
}

exact_status wide_rational::try_narrow(exact_value& out) const noexcept {
    out = {};
    if (!is_inline())
        return exact_status::overflow;
    const auto n = numerator_.small(), d = denominator_.small();
    const auto max = static_cast<std::uint64_t>(INT64_MAX);
    if (n > max + (sign_ < 0) || d > max)
        return exact_status::overflow;
    const auto signed_n = sign_ < 0 ? std::uint64_t{0} - n : n;
    return exact_value::make(std::bit_cast<std::int64_t>(signed_n), static_cast<std::int64_t>(d), out);
}

wide_xz wide_xz::from(exact_xz point) noexcept { return {wide_rational::from(point.x), wide_rational::from(point.z)}; }

exact_status wide_xz::compare(const wide_xz& other, mutable_words scratch, int& order) const noexcept {
    if (z == other.z)
        return x.compare(other.x, scratch, order);
    return z.compare(other.z, scratch, order);
}

exact_status wide_xz::try_narrow(exact_xz& out) const noexcept {
    out = {};
    exact_xz result;
    const auto status = x.try_narrow(result.x);
    if (status != exact_status::ok)
        return status;
    const auto depth_status = z.try_narrow(result.z);
    if (depth_status == exact_status::ok)
        out = result;
    return depth_status;
}

wide_point wide_point::from(exact_point point) noexcept {
    return {wide_rational::from(point.x), wide_rational::from(point.y), wide_rational::from(point.z)};
}

} // namespace khaoz::worlddata::map
