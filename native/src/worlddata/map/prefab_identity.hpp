#pragma once

#include "refusal.hpp"

#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <string_view>
#include <variant>

namespace khaoz::worlddata::map {

class map_root;

struct prefab_identity_record {
    std::string_view id;
    patch_key_view anchor;
};

struct prefab_identity_placement {
    std::string_view id;
    std::optional<std::int64_t> numeric_id;
};

class prefab_identity_registry;
using prefab_identity_registry_result = std::variant<std::unique_ptr<prefab_identity_registry>, refusal>;

/// Checks authored reservations as surface records and placement tiles are admitted.
class prefab_identity_registry {
  public:
    [[nodiscard]] static prefab_identity_registry_result start(const map_root& root) noexcept;
    ~prefab_identity_registry();

    [[nodiscard]] std::optional<refusal> add_record(prefab_identity_record record) noexcept;
    [[nodiscard]] std::optional<refusal> add_placement(const prefab_identity_placement& placement) noexcept;
    [[nodiscard]] std::optional<refusal> finish() const noexcept;

  private:
    struct state;
    explicit prefab_identity_registry(const map_root& root);
    const map_root& root_;
    std::unique_ptr<state> state_;
};

/// Checks global owners, embedded patches, supplied index records and placements in that order.
[[nodiscard]] std::optional<refusal>
validate_prefab_identity(const map_root& root, std::span<const prefab_identity_placement> placements,
                         std::span<const prefab_identity_record> indexed_records = {}) noexcept;

} // namespace khaoz::worlddata::map
