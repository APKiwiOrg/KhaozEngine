#pragma once

#include "map_text.hpp"
#include "plant_retention.hpp"

#include <map>

namespace khaoz::worlddata::map {

class plant_compact_budget final : public plant_retention {
  public:
    plant_compact_budget(const foliage::layer& layer, const plant_limits& limits, plant_work& work,
                         std::int64_t bytes)
        : layer_(layer), limits_(limits), work_(work), limit_(bytes) {}

    [[nodiscard]] bool begin() noexcept override;
    [[nodiscard]] bool sample(std::optional<std::string_view> support, const asset_descriptor& model) override;
    [[nodiscard]] bool finish(std::size_t rows) noexcept override;

  private:
    struct ordinals {
        std::map<std::string_view, std::string_view, ordinal_less> names;
        std::int64_t capacity{};
        bool has_null{};

        [[nodiscard]] std::int64_t workspace() const noexcept;
        [[nodiscard]] std::size_t count() const noexcept { return names.size() + static_cast<std::size_t>(has_null); }
    };

    [[nodiscard]] bool take(std::int64_t bytes) noexcept;
    [[nodiscard]] bool holds(std::string_view value) const;
    [[nodiscard]] bool intern(ordinals& table, std::optional<std::string_view> value);

    const foliage::layer& layer_;
    const plant_limits& limits_;
    plant_work& work_;
    std::int64_t limit_;
    std::int64_t capacity_{};
    ordinals supports_;
    ordinals models_;
};

} // namespace khaoz::worlddata::map
