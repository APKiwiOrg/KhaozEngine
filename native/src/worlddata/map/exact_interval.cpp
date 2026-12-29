#include "exact_affine.hpp"

#include "common/fp_scope.hpp"

#include <cmath>

namespace khaoz::worlddata::map {

wide_integer exact_affine::coefficient_token::load(std::span<const std::byte> storage) const noexcept {
    return length == 0 ? wide_integer{inline_value} : wide_integer::load(storage.subspan(offset, length), sign);
}

exact_interval exact_affine::coefficient_token::interval(const fp::FpScope& scope,
                                                         std::span<const std::byte> storage) const noexcept {
    if (length == 0)
        return exact_interval::integer(scope, inline_value);
    const auto bytes = storage.subspan(offset, length);
    const auto skipped = bytes.size() > 8 ? bytes.size() - 8 : 0;
    std::uint64_t leading = 0;
    for (auto i = bytes.size(); i > skipped; --i)
        leading = (leading << 8U) | std::to_integer<std::uint64_t>(bytes[i - 1]);
    const auto d = std::scalbn(static_cast<double>(leading), static_cast<int>(8 * skipped));
    if (!std::isfinite(d))
        return exact_interval::uncertain();
    const auto positive = interval_detail::enclose(d, d);
    return sign < 0 ? positive.negate() : positive;
}

} // namespace khaoz::worlddata::map
