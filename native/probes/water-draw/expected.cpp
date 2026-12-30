#include "expected.hpp"
#include "files.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <cstdlib>
#include <cstring>

namespace water {
namespace {

// Byte offsets in the constant block of the water shader.
constexpr std::size_t inverse_view_projection = 64;
constexpr std::size_t camera_position = 160;
constexpr std::size_t shore_glint = 240;
constexpr std::size_t optics_rectangle = 1056;
constexpr std::size_t optics_parameters = 1072;

template <std::size_t Count> std::array<float, Count> read(std::span<const std::byte> constants, std::size_t offset) {
    std::array<float, Count> values{};
    std::memcpy(values.data(), constants.subspan(offset, sizeof(values)).data(), sizeof(values));
    return values;
}

struct point {
    float x;
    float z;
};

// Exact for the corners of this field, which are 0 and 12.
int side_of(point a, point b, point p) {
    const double sum = double{b.x} * p.z - double{b.x} * a.z - double{a.x} * p.z - double{b.z} * p.x +
                       double{b.z} * a.x + double{a.z} * p.x;
    return (sum > 0) - (sum < 0);
}

// Texel addresses in the field.
struct addresses {
    std::size_t triangle;
    std::size_t edges;
};

bool contains(std::span<const float> field, addresses at, point p) {
    for (std::size_t i = 0; i < 3; ++i) {
        const int reference = static_cast<int>(field[at.triangle + 9 + i]);
        const std::size_t edge = at.edges + 4 * static_cast<std::size_t>(std::abs(reference) - 1);
        const int turn = side_of({field[edge], field[edge + 1]}, {field[edge + 2], field[edge + 3]}, p);
        if (reference > 0 ? turn < 0 : turn > 0)
            return false;
    }
    return true;
}

std::array<float, step_count> interpolate(std::span<const float, 9> corner, point p) {
    const auto a = corner.subspan<0, 3>();
    const auto b = corner.subspan<3, 3>();
    const auto c = corner.subspan<6, 3>();
    std::array<float, step_count> s{};
    s[0] = b[0] - a[0];
    s[1] = b[1] - a[1];
    s[2] = c[0] - a[0];
    s[3] = c[1] - a[1];
    s[4] = p.x - a[0];
    s[5] = p.z - a[1];
    s[6] = s[0] * s[3];
    s[7] = s[1] * s[2];
    s[8] = s[6] - s[7];
    s[9] = s[4] * s[3];
    s[10] = s[5] * s[2];
    s[11] = s[9] - s[10];
    s[12] = s[0] * s[5];
    s[13] = s[1] * s[4];
    s[14] = s[12] - s[13];
    s[15] = s[11] / s[8];
    s[16] = s[14] / s[8];
    s[17] = b[2] - a[2];
    s[18] = c[2] - a[2];
    s[19] = s[15] * s[17];
    s[20] = a[2] + s[19];
    s[21] = s[16] * s[18];
    s[22] = s[20] + s[21];
    return s;
}

uint32_t bits(float value) { return std::bit_cast<uint32_t>(value); }

} // namespace

std::string_view name_of(uint32_t which) {
    constexpr std::array<std::string_view, value_count> names{
        "world X",   "world Z",     "optical origin X", "localBits.x",        "localBits.y",  "chosen ordinal",
        "numerator", "determinant", "quotient",         "product of step 19", "signed depth", "final fade"};
    constexpr std::array<std::string_view, step_count> steps{
        "step 0 dx",     "step 1 dz",     "step 2 ex",       "step 3 ez",      "step 4 px",      "step 5 pz",
        "step 6 dx*ez",  "step 7 dz*ex",  "step 8 det",      "step 9 px*ez",   "step 10 pz*ex",  "step 11 bn",
        "step 12 dx*pz", "step 13 dz*px", "step 14 cn",      "step 15 bn/det", "step 16 cn/det", "step 17 db",
        "step 18 dc",    "step 19 wb*db", "step 20 a+first", "step 21 wc*dc",  "step 22 depth"};
    return which < value_count ? names[which] : steps[which - first_step];
}

expected_values expect(std::span<const std::byte> constants, std::span<const float> field, found_position found) {
    expected_values result{};
    result.values.fill(not_reached);
    result.steps.fill(not_reached);
    const auto rectangle = read<4>(constants, optics_rectangle);
    const auto parameters = read<4>(constants, optics_parameters);
    const point p{std::bit_cast<float>(found.x) - rectangle[0], std::bit_cast<float>(found.z) - rectangle[1]};
    auto& values = result.values;
    values[world_x] = found.x;
    values[world_z] = found.z;
    values[origin_x] = bits(rectangle[0]);
    values[local_x] = bits(p.x);
    values[local_z] = bits(p.z);

    struct axis {
        float position;
        float inverse_length;
        float count;

        [[nodiscard]] std::size_t cell() const {
            const float mapped = std::clamp(position * inverse_length, 0.0F, 1.0F);
            return static_cast<std::size_t>(std::min(mapped * count, count - 1));
        }
    };
    const axis across{p.x, rectangle[2], field[1]};
    const axis down{p.z, rectangle[3], field[2]};
    const auto columns = static_cast<std::size_t>(field[1]);
    const std::size_t bin = 16 + 2 * (down.cell() * columns + across.cell());
    const auto first = static_cast<std::size_t>(field[bin]);
    const auto count = static_cast<std::size_t>(field[bin + 1]);
    const auto triangles = static_cast<std::size_t>(field[4]);
    const auto edges = static_cast<std::size_t>(field[5]);
    for (std::size_t i = first; i < first + count; ++i) {
        const auto chosen = static_cast<uint32_t>(field[i]);
        const std::size_t triangle = triangles + 12 * std::size_t{chosen};
        if (!contains(field, {triangle, edges}, p))
            continue;
        const auto steps = interpolate(field.subspan(triangle).first<9>(), p);
        std::ranges::transform(steps, result.steps.begin(), bits);
        values[ordinal] = chosen;
        values[numerator] = bits(steps[11]);
        values[determinant] = bits(steps[8]);
        values[quotient] = bits(steps[15]);
        values[product_19] = bits(steps[19]);
        values[signed_depth] = bits(steps[22]);
        const float depth = std::max(0.0F, steps[22] - parameters[0]);
        const float share = std::clamp(depth / read<1>(constants, shore_glint)[0], 0.0F, 1.0F);
        values[fade] = bits(share * share * (3.0F - 2.0F * share));
        break;
    }
    return result;
}

std::array<float, 2> still_water(std::span<const std::byte> constants, std::size_t pixel) {
    // Each run of four is one row of the host matrix, which multiplies from the left.
    const auto inverse = read<16>(constants, inverse_view_projection);
    const auto eye = read<3>(constants, camera_position);
    const auto [row, column] = std::lldiv(static_cast<long long>(pixel), side);
    const double x = (static_cast<double>(column) + 0.5) / (side / 2.0) - 1;
    const double y = 1 - (static_cast<double>(row) + 0.5) / (side / 2.0);
    std::array<double, 4> far_point{};
    for (std::size_t lane = 0; lane < 4; ++lane)
        far_point[lane] = x * inverse[lane] + y * inverse[4 + lane] + inverse[8 + lane] + inverse[12 + lane];
    const auto toward = [&](std::size_t axis) { return far_point[axis] / far_point[3] - eye[axis]; };
    const double distance = -eye[1] / toward(1);
    return {static_cast<float>(eye[0] + distance * toward(0)), static_cast<float>(eye[2] + distance * toward(2))};
}

bool comparison::same() const {
    if (found == wanted)
        return true;
    if (found == not_reached || wanted == not_reached)
        return false;
    const float difference = std::abs(std::bit_cast<float>(found) - std::bit_cast<float>(wanted));
    if (which == world_x || which == world_z)
        return difference <= 0.001F;
    return which == fade && difference <= 0.0001F;
}

} // namespace water
