#pragma once

#include "root_block.hpp"
#include "surface_records.hpp"

#include <optional>

namespace khaoz::worlddata::map {

struct water_medium {
    std::string_view key;
    float wade_speed_scale;
};

struct water_body {
    std::string_view id;
    float surface_y;
    std::string_view medium;
    std::string_view render_material;
    water_domain domain;
    std::span<const record_ref> covers;
    std::optional<std::string_view> display_name;
};

/// Authored water in the order in which the file supplied it.
class water_block final : public root_block {
  public:
    ~water_block() override;

    [[nodiscard]] std::span<const water_medium> media() const noexcept { return media_; }
    [[nodiscard]] std::span<const water_body> bodies() const noexcept { return bodies_; }
    void write(form_writer& out) const override;

    [[nodiscard]] static std::unique_ptr<const root_block> retain_views(std::span<const water_medium> media,
                                                                        std::span<const water_body> bodies);

  private:
    friend std::unique_ptr<const root_block> read_water(const json_value&, std::string_view);

    explicit water_block(bool owning);
    struct storage;
    std::unique_ptr<storage> storage_;
    std::span<const water_medium> media_;
    std::span<const water_body> bodies_;
};

void write_water_body(form_writer& out, const water_body& body);
void write_water_medium(form_writer& out, const water_medium& medium);

[[nodiscard]] std::unique_ptr<const root_block> read_water(const json_value& value, std::string_view path);

} // namespace khaoz::worlddata::map
