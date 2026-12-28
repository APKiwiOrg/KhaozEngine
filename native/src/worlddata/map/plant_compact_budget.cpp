#include "plant_compact_budget.hpp"

#include "asset_manifest.hpp"

#include <algorithm>
#include <array>

namespace khaoz::worlddata::map {
namespace {

constexpr std::int64_t construction_controls = 256, frozen_controls = 248;

constexpr std::int64_t aligned(std::int64_t bytes) noexcept { return (bytes + 7) & ~std::int64_t{7}; }

constexpr std::int64_t array_bytes(std::int64_t count, std::int64_t element) noexcept {
    return aligned(24 + count * element);
}

std::int64_t text_bytes(std::string_view text) noexcept {
    return aligned(22 + 2 * static_cast<std::int64_t>(utf16_length(text)));
}

bool same_reference(std::string_view a, std::string_view b) noexcept {
    return a.data() == b.data() && a.size() == b.size();
}

} // namespace

std::int64_t plant_compact_budget::ordinals::workspace() const noexcept {
    return capacity == 0 ? 0 : array_bytes(capacity, 8) + array_bytes(capacity, 4);
}

bool plant_compact_budget::take(std::int64_t bytes) noexcept {
    if (bytes > limit_ - work_.retained_bytes)
        return false;
    work_.retained_bytes += bytes;
    return true;
}

bool plant_compact_budget::begin() noexcept {
    const auto metadata = 32 + text_bytes(layer_.id) +
                          (same_reference(layer_.id, layer_.sampling.id) ? 0 : text_bytes(layer_.sampling.id));
    return take(construction_controls + metadata);
}

bool plant_compact_budget::holds(std::string_view value) const {
    const auto owns = [value](const auto& names) {
        const auto found = names.find(value);
        return found != names.end() && same_reference(found->second, value);
    };
    return same_reference(value, layer_.id) || same_reference(value, layer_.sampling.id) ||
           owns(models_.names) || owns(supports_.names);
}

bool plant_compact_budget::intern(ordinals& table, std::optional<std::string_view> value) {
    if (!value) {
        table.has_null = true;
        return true;
    }
    if (table.names.contains(*value))
        return true;
    if (!holds(*value) && !take(text_bytes(*value)))
        return false;
    if ((static_cast<std::int64_t>(table.count()) + 1) * 2 > table.capacity) {
        const auto old = table.workspace();
        const auto grown = table.capacity == 0 ? 4 : table.capacity * 2;
        if (!take(array_bytes(grown, 8) + array_bytes(grown, 4)))
            return false;
        table.capacity = grown;
        work_.retained_bytes -= old;
    }
    table.names.emplace(*value, *value);
    return true;
}

bool plant_compact_budget::sample(std::optional<std::string_view> support, const asset_descriptor& model) {
    if (work_.samples >= std::min<std::int64_t>(limits_.samples, limits_.query_samples) ||
        !intern(supports_, support) || !intern(models_, model.id))
        return false;
    if (work_.samples < capacity_)
        return true;
    const auto grown = capacity_ == 0 ? 4 : 2 * capacity_;
    if (!take(array_bytes(grown, 96)))
        return false;
    if (capacity_ != 0)
        work_.retained_bytes -= array_bytes(capacity_, 96);
    capacity_ = grown;
    return true;
}

bool plant_compact_budget::finish(std::size_t rows) noexcept {
    constexpr auto digest_bytes = aligned(22 + 2 * 64);
    if (!take(digest_bytes) || !take(frozen_controls))
        return false;
    constexpr std::array element_bytes{64, 12, 4, 4, 4, 4, 4};
    for (const auto element : element_bytes)
        if (!take(array_bytes(static_cast<std::int64_t>(rows), element)))
            return false;
    if (!take(array_bytes(static_cast<std::int64_t>(models_.count()), 8)) ||
        !take(array_bytes(static_cast<std::int64_t>(supports_.count()), 8)))
        return false;
    work_.retained_bytes -= construction_controls + models_.workspace() + supports_.workspace();
    if (capacity_ != 0)
        work_.retained_bytes -= array_bytes(capacity_, 96);
    return true;
}

} // namespace khaoz::worlddata::map
