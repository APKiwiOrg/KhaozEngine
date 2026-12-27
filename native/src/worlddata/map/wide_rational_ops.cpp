#include "wide_rational.hpp"

namespace khaoz::worlddata::map {

exact_status wide_rational::add(const wide_rational& other, wide_rational_storage storage,
                                wide_rational& out) const noexcept {
    return sum(other, false, storage, out);
}

exact_status wide_rational::subtract(const wide_rational& other, wide_rational_storage storage,
                                     wide_rational& out) const noexcept {
    return sum(other, true, storage, out);
}

exact_status wide_rational::sum(const wide_rational& other, bool subtract, wide_rational_storage storage,
                                wide_rational& out) const noexcept {
    const auto sign_b = subtract ? -other.sign_ : other.sign_;
    if (other.sign_ == 0) {
        if (is_inline()) {
            out = *this;
            return exact_status::ok;
        }
        return publish(parts(), storage.result, out);
    }
    if (sign_ == 0) {
        if (other.is_inline()) {
            out = subtract ? other.negate() : other;
            return exact_status::ok;
        }
        auto source = other.parts();
        source.sign = sign_b;
        return publish(source, storage.result, out);
    }
    const bool same_sign = sign_ == sign_b;
    if (is_inline() && other.is_inline()) {
        const auto an = numerator_.small(), ad = denominator_.small();
        const auto bn = other.numerator_.small(), bd = other.denominator_.small();
        const bool equal_denominator = ad == bd;
        const auto left = equal_denominator ? uint128::from(an) : product(an, bd);
        const auto right = equal_denominator ? uint128::from(bn) : product(bn, ad);
        const auto denominator = equal_denominator ? uint128::from(ad) : product(ad, bd);
        if (!same_sign) {
            const bool left_larger = left >= right;
            const auto magnitude = left_larger ? left - right : right - left;
            return reduce_short(left_larger ? sign_ : sign_b, magnitude, denominator, storage.result, out);
        }
        const auto magnitude = left + right;
        if (magnitude >= left)
            return reduce_short(sign_, magnitude, denominator, storage.result, out);
    }

    wide_detail::scratch memory(storage.scratch);
    const auto a = parts();
    const auto b = other.parts();
    const bool equal_denominator = wide_detail::compare(a.denominator, b.denominator) == 0;
    const auto left = equal_denominator ? a.numerator : wide_detail::multiply(memory, a.numerator, b.denominator);
    const auto right = equal_denominator ? b.numerator : wide_detail::multiply(memory, b.numerator, a.denominator);
    const auto denominator =
        equal_denominator ? a.denominator : wide_detail::multiply(memory, a.denominator, b.denominator);
    if (same_sign)
        return reduce({sign_, wide_detail::add(memory, left, right), denominator}, memory, storage, out);
    const bool left_larger = wide_detail::compare(left, right) >= 0;
    return reduce(
        {left_larger ? sign_ : sign_b,
         left_larger ? wide_detail::subtract(memory, {left, right}) : wide_detail::subtract(memory, {right, left}),
         denominator},
        memory, storage, out);
}

exact_status wide_rational::multiply(const wide_rational& other, wide_rational_storage storage,
                                     wide_rational& out) const noexcept {
    return product_with(other, false, storage, out);
}

exact_status wide_rational::divide_by(const wide_rational& other, wide_rational_storage storage,
                                      wide_rational& out) const noexcept {
    if (other.sign_ == 0)
        return exact_status::zero_denominator;
    return product_with(other, true, storage, out);
}

exact_status wide_rational::product_with(const wide_rational& other, bool divide, wide_rational_storage storage,
                                         wide_rational& out) const noexcept {
    if (sign_ == 0 || other.sign_ == 0) {
        out = {};
        return exact_status::ok;
    }
    const auto sign = sign_ * other.sign_;
    const auto& right_n = divide ? other.denominator_ : other.numerator_;
    const auto& right_d = divide ? other.numerator_ : other.denominator_;
    if (is_inline() && other.is_inline())
        return reduce_short(sign, product(numerator_.small(), right_n.small()),
                            product(denominator_.small(), right_d.small()), storage.result, out);
    wide_detail::scratch memory(storage.scratch);
    auto numerator = wide_detail::multiply(memory, numerator_.view(), right_n.view());
    auto denominator = wide_detail::multiply(memory, denominator_.view(), right_d.view());
    return reduce({sign, numerator, denominator}, memory, storage, out);
}

} // namespace khaoz::worlddata::map
