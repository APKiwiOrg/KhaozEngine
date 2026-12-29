#include "accessor_scans.hpp"

#include "geometry_streams.hpp"

#include "accessor_values.hpp"
#include "matrix_checks.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <limits>

namespace khaoz::render::gltf {
namespace {

constexpr float unit_length_tolerance = 0.00674F;
constexpr float weight_step = 2e-7F;

std::uint32_t restart_value(component_type type) noexcept {
    return type == component_type::u8    ? 0xFFU
           : type == component_type::u16 ? 0xFFFFU
                                         : std::numeric_limits<std::uint32_t>::max();
}

using raw_element = std::array<double, 16>;

void load_element(const byte_view& bytes, std::uint64_t offset, const checked_accessor& accessor, raw_element& raw) {
    const std::uint32_t width = component_bytes(accessor.component);
    for (std::uint32_t c = 0; c < component_count(accessor.element); ++c)
        raw[c] = load_component(bytes, offset + std::uint64_t{c} * width, accessor.component);
}

void note(std::optional<std::uint32_t>& first, bool failed, std::uint32_t element) noexcept {
    if (failed && !first)
        first = element;
}

// The weights of one element over one or two accessors, held as raw values of the same component type.
bool weights_sum_to_one(std::span<const double> raw, component_type type) noexcept {
    if (type == component_type::u8 || type == component_type::u16) {
        double sum = 0;
        for (const double weight : raw)
            sum += weight;
        return sum == (type == component_type::u8 ? 255.0 : 65535.0);
    }
    float sum = 0;
    float nonzero = 0;
    for (const double value : raw) {
        const auto weight = static_cast<float>(value);
        if (std::isnan(weight) || weight < 0 || weight > 1)
            return false;
        if (weight > 0) {
            sum += weight;
            nonzero += 1;
        }
    }
    return std::fabs(sum - 1) <= weight_step * nonzero;
}

bool unit_length(const std::array<float, 16>& value) noexcept {
    if (!std::isfinite(value[0]) || !std::isfinite(value[1]) || !std::isfinite(value[2]))
        return false;
    const float length = std::sqrt(value[0] * value[0] + value[1] * value[1] + value[2] * value[2]);
    return std::fabs(length - 1) <= unit_length_tolerance;
}

void judge_element(const checked_accessor& accessor, const raw_element& raw, std::uint32_t element,
                   accessor_facts& facts) {
    const std::uint32_t components = component_count(accessor.element);
    std::array<float, 16> value{};
    bool finite = true;
    bool negative = false;
    for (std::uint32_t c = 0; c < components; ++c) {
        value[c] = decode(raw[c], accessor.component, accessor.normalized);
        finite = finite && std::isfinite(value[c]);
        negative = negative || value[c] < 0;
        if (value[c] > facts.largest)
            facts.largest = value[c];
        if (accessor.component != component_type::f32 && raw[c] > 0)
            facts.largest_integer = std::max(facts.largest_integer, static_cast<std::uint32_t>(raw[c]));
    }
    note(facts.not_finite, !finite, element);
    note(facts.negative, negative, element);
    if (accessor.element == element_type::vec3 || accessor.element == element_type::vec4)
        note(facts.not_unit, !unit_length(value), element);
    if (accessor.element == element_type::vec4)
        note(facts.bad_sign, value[3] != 1 && value[3] != -1, element);
    if (accessor.element == element_type::scalar && accessor.component != component_type::f32)
        note(facts.restart, raw[0] == static_cast<double>(restart_value(accessor.component)), element);
}

// The matrix that is handed out is the base data alone, zeros without a view, so the rule judges that one.
void judge_matrix(const checked_accessor& accessor, const raw_element& raw, std::uint32_t element,
                  accessor_facts& facts) {
    std::array<float, 16> value{};
    for (std::uint32_t c = 0; c < value.size(); ++c)
        value[c] = decode(raw[c], accessor.component, accessor.normalized);
    note(facts.bad_matrix, !affine(value) || !invertible(value), element);
}

// min and max, and the weights, look at the base data alone, as the loader of today does.
void judge_base(const checked_accessor& accessor, const accessor_row& row, const raw_element& raw,
                std::uint32_t element, accessor_facts& facts) {
    const std::uint32_t components = component_count(accessor.element);
    if (!row.min.empty()) {
        for (std::uint32_t c = 0; c < components; ++c) {
            const auto value = static_cast<float>(raw[c]);
            const bool outside = value < static_cast<float>(row.min[c]) || value > static_cast<float>(row.max[c]);
            note(facts.outside_declared, outside, element);
        }
    }
    if (accessor.element == element_type::vec4)
        note(facts.bad_weights, !weights_sum_to_one(std::span{raw}.first(4), accessor.component), element);
}

} // namespace

accessor_scans::accessor_scans(std::span<const checked_accessor> accessors, std::span<const accessor_row> rows,
                               work_count& work)
    : accessors_(accessors), rows_(rows), work_(work), facts_(accessors.size()) {}

const accessor_facts& accessor_scans::facts(accessor_index accessor) {
    std::optional<accessor_facts>& kept = facts_[accessor.get()];
    if (kept)
        return *kept;
    const checked_accessor& shape = accessors_[accessor.get()];
    const subject at{gltf_table::accessors, accessor.get()};
    const std::uint64_t entries = shape.sparse ? shape.sparse->count : 0;
    work_.visit(shape.count + entries, at);
    const std::vector<std::uint32_t> changed = replacements(shape, at);
    accessor_facts facts;
    raw_element raw{};
    for (std::uint32_t element = 0; element < shape.count; ++element) {
        raw.fill(0);
        if (shape.view) {
            load_element(shape.base, std::uint64_t{element} * shape.stride, shape, raw);
            judge_base(shape, rows_[accessor.get()], raw, element, facts);
        }
        if (shape.element == element_type::mat4)
            judge_matrix(shape, raw, element, facts);
        if (shape.sparse && changed[element] != not_replaced)
            load_element(shape.sparse->values, std::uint64_t{changed[element]} * shape.element_bytes, shape, raw);
        judge_element(shape, raw, element, facts);
    }
    return kept.emplace(facts);
}

void accessor_scans::require_finite(accessor_index accessor) {
    if (accessors_[accessor.get()].component != component_type::f32)
        return;
    if (const auto bad = facts(accessor).not_finite)
        refuse(refusal_reason::accessor_value_not_finite, {gltf_table::accessors, accessor.get()}, *bad);
}

std::optional<std::uint32_t> accessor_scans::bad_weight_pair(accessor_index first, accessor_index second) {
    const auto pair = std::pair{first.get(), second.get()};
    if (const auto kept = pairs_.find(pair); kept != pairs_.end())
        return kept->second;
    const checked_accessor& a = accessors_[first.get()];
    const checked_accessor& b = accessors_[second.get()];
    work_.visit(std::uint64_t{2} * a.count, {gltf_table::accessors, first.get()});
    std::optional<std::uint32_t> bad;
    raw_element left{};
    raw_element right{};
    std::array<double, 8> both{};
    for (std::uint32_t element = 0; element < a.count && !bad; ++element) {
        load_element(a.base, std::uint64_t{element} * a.stride, a, left);
        load_element(b.base, std::uint64_t{element} * b.stride, b, right);
        std::copy_n(left.begin(), 4, both.begin());
        std::copy_n(right.begin(), 4, both.begin() + 4);
        if (!weights_sum_to_one(both, a.component))
            bad = element;
    }
    return pairs_.emplace(pair, bad).first->second;
}

std::optional<std::uint32_t> accessor_scans::drawn_index_past(std::uint32_t mode, accessor_index accessor,
                                                              std::uint32_t bound) {
    const checked_accessor& shape = accessors_[accessor.get()];
    triangle_stream triangles;
    triangles.index.shape = &shape;
    triangles.mode = mode;
    triangles.count = shape.count;
    const auto each_corner = [&](const auto& visit) {
        work_.visit(shape.count, {gltf_table::accessors, accessor.get()});
        for_triangles(triangles, [&](const std::array<std::uint32_t, 3>& triangle) {
            for (const std::uint32_t corner : triangle)
                visit(corner);
        });
    };
    const auto key = std::pair{accessor.get(), mode};
    auto kept = largest_drawn_.find(key);
    if (kept == largest_drawn_.end()) {
        std::uint32_t largest = 0;
        each_corner([&](std::uint32_t corner) { largest = std::max(largest, corner); });
        kept = largest_drawn_.emplace(key, largest).first;
    }
    std::optional<std::uint32_t> past;
    // Only a file that is refused at once reads the accessor a second time.
    if (kept->second >= bound)
        each_corner([&](std::uint32_t corner) {
            if (!past && corner >= bound)
                past = corner;
        });
    return past;
}

} // namespace khaoz::render::gltf
