#include "worlddata/map/plant_row_bounds.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>
#include <ostream>
#include <vector>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::map;
namespace lanes = khaoz::render::animation::lanes;

using box_bits = std::array<std::uint64_t, 6>;

struct posed_rows {
    std::vector<plant_model_extent> models;
    std::vector<tiles::world_matrix> transforms;
    std::vector<std::int32_t> model_indices;

    void add(const plant_model_extent& model, const tiles::world_matrix& transform) {
        model_indices.push_back(static_cast<std::int32_t>(models.size()));
        models.push_back(model);
        transforms.push_back(transform);
    }

    [[nodiscard]] std::optional<box_bits> bounds(const khaoz::fp::FpScope& scope, lanes::form form) const {
        std::vector<const plant_model_extent*> table;
        table.reserve(models.size());
        for (const auto& model : models)
            table.push_back(&model);
        const auto box = plant_row_bounds(scope, {transforms, model_indices, table}, form);
        return box ? std::optional(bits_of(*box)) : std::nullopt;
    }

    static box_bits bits_of(const plant_box& box) {
        return {std::bit_cast<std::uint64_t>(box.min_x), std::bit_cast<std::uint64_t>(box.min_y),
                std::bit_cast<std::uint64_t>(box.min_z), std::bit_cast<std::uint64_t>(box.max_x),
                std::bit_cast<std::uint64_t>(box.max_y), std::bit_cast<std::uint64_t>(box.max_z)};
    }
};

// Math.Min puts the negative zero below the other one.
double least(double left, double right) {
    return left == right ? (std::signbit(left) ? left : right) : std::min(left, right);
}

double most(double left, double right) { return -least(-left, -right); }

/// The managed loop over the eight corners of each row.
std::optional<box_bits> corner_by_corner(const posed_rows& rows, bool fused) {
    constexpr auto infinity = std::numeric_limits<double>::infinity();
    std::array<double, 3> low{infinity, infinity, infinity}, high{-infinity, -infinity, -infinity};
    for (std::size_t row = 0; row < rows.transforms.size(); ++row) {
        const auto& model = rows.models[row];
        const auto& matrix = rows.transforms[row].rows;
        for (unsigned corner = 0; corner < 8; ++corner) {
            const float x = ((corner & 1U) == 0 ? model.minimum.x : model.maximum.x) * model.units_to_metres;
            const float y = ((corner & 2U) == 0 ? model.minimum.y : model.maximum.y) * model.units_to_metres;
            const float z = ((corner & 4U) == 0 ? model.minimum.z : model.maximum.z) * model.units_to_metres;
            for (std::size_t axis = 0; axis < 3; ++axis) {
                float sum = matrix[0][axis] * x;
                sum = fused ? std::fma(matrix[1][axis], y, sum) : matrix[1][axis] * y + sum;
                sum = fused ? std::fma(matrix[2][axis], z, sum) : matrix[2][axis] * z + sum;
                sum += matrix[3][axis];
                if (!std::isfinite(sum))
                    return std::nullopt;
                low[axis] = least(low[axis], sum - static_cast<double>(model.motion_padding));
                high[axis] = most(high[axis], sum + static_cast<double>(model.motion_padding));
            }
        }
    }
    return posed_rows::bits_of({low[0], low[1], low[2], high[0], high[1], high[2]});
}

struct number_stream {
    std::uint64_t state;

    float next(float reach) {
        state = state * 6364136223846793005U + 1442695040888963407U;
        return std::ldexp(static_cast<float>(static_cast<std::int32_t>(state >> 32U)), -31) * reach;
    }
};

posed_rows scattered_rows(std::uint64_t seed) {
    number_stream numbers{seed};
    posed_rows rows;
    for (std::size_t row = 0; row < 3; ++row) {
        plant_model_extent model;
        const auto pair = [&](float& low, float& high) {
            low = numbers.next(3), high = numbers.next(3);
            if (high < low)
                std::swap(low, high);
        };
        pair(model.minimum.x, model.maximum.x);
        pair(model.minimum.y, model.maximum.y);
        pair(model.minimum.z, model.maximum.z);
        model.units_to_metres = 1.0F + numbers.next(0.9F);
        model.motion_padding = std::abs(numbers.next(0.5F));
        tiles::world_matrix transform{};
        for (std::size_t line = 0; line < 4; ++line)
            for (std::size_t axis = 0; axis < 3; ++axis)
                transform.rows[line][axis] = numbers.next(line == 3 ? 900.0F : 1.5F);
        transform.rows[3][3] = 1;
        rows.add(model, transform);
    }
    return rows;
}

/// One row whose corners lie on both zeros of an axis. Padding of plus zero keeps the sign of the low side, of minus
/// zero that of the high side.
posed_rows zero_rows(bool negative_first, float padding) {
    const auto zero = negative_first ? 0.0F : -0.0F;
    posed_rows rows;
    tiles::world_matrix transform{};
    for (auto& line : transform.rows)
        line = {zero, zero, zero, 0.0F};
    transform.rows[3] = {-0.0F, -0.0F, -0.0F, 1.0F};
    rows.add({"zero", {-1, -1, -1}, {0, 0, 0}, 1.0F, padding}, transform);
    return rows;
}

posed_rows large_row(float size) {
    posed_rows rows;
    tiles::world_matrix transform{};
    transform.rows = {{{2, 0, 0, 0}, {0, 2, 0, 0}, {0, 0, 2, 0}, {0, 0, 0, 1}}};
    rows.add({"large", {0, 0, 0}, {1, 1, size}, 1.0F, 0.0F}, transform);
    return rows;
}

void check_forms(const khaoz::fp::FpScope& scope, const posed_rows& rows) {
    CHECK(rows.bounds(scope, lanes::form::two_step) == corner_by_corner(rows, false));
    CHECK(rows.bounds(scope, lanes::form::fused_slow) == corner_by_corner(rows, true));
    if (lanes::processor_has_fused_multiply_add())
        CHECK(rows.bounds(scope, lanes::form::fused_fast) == corner_by_corner(rows, true));
}

} // namespace

TEST_CASE("posed plant rows keep the bits of the managed corners in every form" *
          doctest::test_suite("map_plant_row_bounds")) {
    const khaoz::fp::FpScope scope;
    std::size_t rounded_apart = 0;
    for (std::uint64_t seed = 1; seed <= 200; ++seed) {
        CAPTURE(seed);
        const auto rows = scattered_rows(seed);
        check_forms(scope, rows);
        rounded_apart += corner_by_corner(rows, false) == corner_by_corner(rows, true) ? 0 : 1;
    }
    CHECK(rounded_apart > 0);
    for (const bool negative_first : {false, true}) {
        CAPTURE(negative_first);
        const auto below = zero_rows(negative_first, 0.0F), above = zero_rows(negative_first, -0.0F);
        check_forms(scope, below);
        check_forms(scope, above);
        CHECK(below.bounds(scope, lanes::form::two_step).value_or(box_bits{}).front() ==
              std::bit_cast<std::uint64_t>(-0.0));
        CHECK(above.bounds(scope, lanes::form::two_step).value_or(box_bits{1, 1, 1, 1, 1, 1}).back() == 0);
    }
    check_forms(scope, large_row(1e38F));
    const auto past = large_row(std::numeric_limits<float>::max());
    // The corners with the low z alone, and a row that stands behind good ones.
    auto below_all = large_row(1);
    below_all.models.front().minimum.z = -std::numeric_limits<float>::max();
    auto behind = scattered_rows(1);
    behind.add(past.models.front(), past.transforms.front());
    for (const auto& rows : {past, below_all, behind}) {
        check_forms(scope, rows);
        CHECK_FALSE(rows.bounds(scope, lanes::form::two_step).has_value());
    }
}
