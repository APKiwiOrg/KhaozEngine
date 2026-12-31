#include "letter_blur.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <vector>

namespace khaoz::render::text {
namespace {

// The weights from the middle to one end, which add up to one over both sides.
std::vector<float> bell(float deviation) {
    std::vector<float> weights(static_cast<size_t>(blur_reach(deviation)) + 1);
    float sum = 0;
    for (size_t index = 0; index < weights.size(); ++index) {
        const float place = static_cast<float>(index) / deviation;
        weights[index] = std::exp(-0.5F * place * place);
        sum += index == 0 ? weights[index] : 2 * weights[index];
    }
    for (float& weight : weights)
        weight /= sum;
    return weights;
}

// Lines of the picture that lie beside each other, and the way from one pixel of a line to the next.
struct lines {
    size_t count;
    size_t step;
    size_t length;
    size_t stride;
};

void blur_lines(std::vector<float>& pixels, const lines& along, float deviation) {
    if (deviation <= 0)
        return;
    const auto weights = bell(deviation);
    const size_t reach = weights.size() - 1;
    // Room on both sides spares a check for each weight.
    std::vector<float> line(along.length + 2 * reach);
    for (size_t index = 0; index < along.count; ++index) {
        float* const first = pixels.data() + index * along.step;
        for (size_t at = 0; at < along.length; ++at)
            line[reach + at] = first[at * along.stride];
        for (size_t at = 0; at < along.length; ++at) {
            const float* const middle = line.data() + reach + at;
            float sum = weights[0] * *middle;
            for (size_t away = 1; away <= reach; ++away)
                sum += weights[away] * (middle[away] + *(middle - away));
            first[at * along.stride] = sum;
        }
    }
}

} // namespace

int blur_reach(float deviation) noexcept { return static_cast<int>(std::ceil(3 * deviation)); }

void blur(std::span<uint8_t> pixels, int width, const blur_size& size) {
    const auto columns = static_cast<size_t>(width);
    const size_t rows = pixels.size() / columns;
    std::vector<float> values(pixels.begin(), pixels.end());
    blur_lines(values, {.count = rows, .step = columns, .length = columns, .stride = 1}, size.across);
    blur_lines(values, {.count = columns, .step = 1, .length = rows, .stride = columns}, size.down);
    std::ranges::transform(values, pixels.begin(),
                           [](float value) { return static_cast<uint8_t>(std::min(value + 0.5F, 255.0F)); });
}

} // namespace khaoz::render::text
