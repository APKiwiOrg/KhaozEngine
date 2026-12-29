#pragma once

#include "scene_acquisition_admission.hpp"
#include "scene_witness.hpp"

#include <array>
#include <cstdint>
#include <memory>
#include <set>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

struct water_witness_key {
    std::string_view kind;
    std::string_view id;
};

struct water_witness_rows {
    std::span<const scene_resource_identity> parent;
    std::span<const water_witness_key> acquired;
    std::span<const std::uint32_t> append;
    bool filtered = false;

    template <typename Observe> void visit(Observe observe) const {
        for (const auto& row : parent)
            observe(row.kind, row.id);
        if (filtered) {
            for (const auto rank : append)
                observe(acquired[rank].kind, acquired[rank].id);
        } else {
            for (const auto& row : acquired)
                observe(row.kind, row.id);
        }
    }
};

struct water_scope_witness {
    std::string_view closure_hash;
    std::string_view generation;
    std::string_view scope_digest;
    std::array<water_witness_rows, 4> rows;
    bool complete_for_scope;
    bool whole_world_complete;
};

class water_scope_witnesses {
  public:
    [[nodiscard]] water_scope_witness requested() const noexcept;
    [[nodiscard]] water_scope_witness acquired() const noexcept;
    [[nodiscard]] std::uint64_t inventory() const noexcept;
    /// The shared parent witness grows with the window's resource keys and text.
    [[nodiscard]] std::uint64_t excluded_inventory() const noexcept;

  private:
    friend class water_scope_witness_inventory;

    std::shared_ptr<const scene_witness> parent_;
    std::array<char, 64> digest_{};
    std::unique_ptr<char[]> text_;
    std::size_t text_bytes_ = 0;
    std::array<std::vector<water_witness_key>, 4> rows_;
    std::array<std::vector<std::uint32_t>, 2> appended_;
    bool complete_ = false;
};

class water_scope_witness_inventory {
  public:
    void record(scene_witness witness, scene_acquisition_admission::workspace& workspace);
    void cell(std::string id, scene_acquisition_admission::workspace& workspace);
    [[nodiscard]] water_scope_witnesses finish(const fp::FpScope& scope, std::shared_ptr<const scene_witness> parent,
                                               std::string_view policy, bool complete,
                                               scene_acquisition_admission::workspace* workspace = nullptr) const;

  private:
    using keys = std::set<scene_resource_identity, scene_identity_less>;
    using first_seen = std::vector<const scene_resource_identity*>;

    static void insert(keys& target, scene_resource_identity row, scene_acquisition_admission::workspace& workspace,
                       first_seen* order = nullptr);
    [[nodiscard]] std::string scope_digest(const fp::FpScope& scope, std::string_view policy) const;

    keys required_, present_, empty_, unavailable_;
    first_seen empty_order_, unavailable_order_;
    std::vector<std::string> scopes_, cells_;
};

} // namespace khaoz::worlddata::map
