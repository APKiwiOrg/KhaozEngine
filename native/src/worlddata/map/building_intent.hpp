#pragma once

#include "building_records.hpp"
#include "root_block.hpp"

namespace khaoz::worlddata::map {

struct building_intent_records {
    std::int32_t payload_version;
    std::vector<prefab_roof_link> roof_links;
    std::vector<prefab_roof_group> roof_groups;
    std::vector<prefab_light> lights;
    std::vector<prefab_marker> markers;
    std::vector<prefab_reference> roofs;
    std::vector<prefab_storey> storeys;
};

class building_intent_block final : public root_block {
  public:
    ~building_intent_block() override;

    [[nodiscard]] const building_intent_records& data() const noexcept;
    void write(form_writer& out) const override;

  private:
    friend std::unique_ptr<const root_block> read_building_intent(const json_value&, std::string_view);

    building_intent_block();
    struct storage;
    std::unique_ptr<storage> storage_;
};

[[nodiscard]] std::unique_ptr<const root_block> read_building_intent(const json_value& value, std::string_view path);

} // namespace khaoz::worlddata::map
