#include "plant_cell_cache.hpp"

#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr unsigned space_shift = 8U;
constexpr std::uint32_t check_mask = (1U << space_shift) - 1U;

} // namespace

bool plant_cell_probe::constant() const noexcept {
    return (observed & check_mask) == static_cast<std::uint32_t>(plant_cell_check::constant);
}

std::optional<std::string_view> plant_cell_probe::space() const noexcept {
    const auto encoded = observed >> space_shift;
    if (encoded == 0)
        return std::nullopt;
    return proof->spaces()[encoded - 1U].record->id;
}

void plant_cell_probe::remember(const support_result& result, plant_cell_metrics* metrics) const noexcept {
    if (word == nullptr || observed != 0 || result.status() == support_status::capacity_exceeded)
        return;

    auto check = plant_cell_check::exact_result;
    if (result.status() == support_status::supported && result.face && result.face->patch == cell.patch &&
        result.face->cell == cell.slot && result.face->owner == cell.patch.surface_id)
        check = proof->check(cell);

    std::uint32_t value = static_cast<std::uint32_t>(check);
    if (check == plant_cell_check::constant && result.space) {
        const auto index = proof->spaces().find(*result.space);
        if (index >= (UINT32_MAX >> space_shift))
            return;
        value |= (static_cast<std::uint32_t>(index) + 1U) << space_shift;
    }

    std::uint32_t expected = 0;
    if (word->compare_exchange_strong(expected, value, std::memory_order_relaxed) && metrics != nullptr)
        ++metrics->checks[static_cast<std::size_t>(check)];
}

plant_cell_cache::plant_cell_cache(plant_cell_proof proof, std::size_t cells)
    : proof_(std::move(proof)), words_(std::make_unique<std::atomic<std::uint32_t>[]>(cells)) {}

plant_cell_probe plant_cell_cache::read(std::size_t index, plant_proof_cell cell) const noexcept {
    auto& word = words_[index];
    return {&proof_, &word, cell, word.load(std::memory_order_relaxed)};
}

} // namespace khaoz::worlddata::map
