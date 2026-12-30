#pragma once

#include "plant_cell_proof.hpp"

#include <array>
#include <atomic>
#include <memory>

namespace khaoz::worlddata::map {

struct plant_cell_metrics {
    std::uint64_t questions = 0;
    std::uint64_t roots = 0;
    std::uint64_t hits = 0;
    std::array<std::uint64_t, static_cast<std::size_t>(plant_cell_check::exact_result) + 1> checks{};
    std::uint64_t uncached_clearance_queries = 0;
};

struct plant_cell_probe {
    const plant_cell_proof* proof = nullptr;
    std::atomic<std::uint32_t>* word = nullptr;
    plant_proof_cell cell{};
    std::uint32_t observed = 0;

    [[nodiscard]] bool constant() const noexcept;
    [[nodiscard]] std::optional<std::string_view> space() const noexcept;
    void remember(const support_result& result, plant_cell_metrics* metrics) const noexcept;
};

/// One packed proof result per present grid cell.
class plant_cell_cache {
  public:
    plant_cell_cache(plant_cell_proof proof, std::size_t cells);
    [[nodiscard]] plant_cell_probe read(std::size_t index, plant_proof_cell cell) const noexcept;

  private:
    plant_cell_proof proof_;
    std::unique_ptr<std::atomic<std::uint32_t>[]> words_;
};

} // namespace khaoz::worlddata::map
