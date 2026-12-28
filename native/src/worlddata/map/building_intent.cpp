#include "building_intent.hpp"

#include "building_codec.hpp"
#include "map_root.hpp"

#include "common/fp_scope.hpp"

namespace khaoz::worlddata::map {
namespace prefab_wire {

template <> struct dto<building_intent_records> {
    using intent = building_intent_records;
    static constexpr auto fields = std::tuple{
        dto_field{"payloadVersion", &intent::payload_version},
        dto_field{"roofLinks", &intent::roof_links, true, omit_member::never, nullptr,
                  &write_dto_sorted<prefab_roof_link, by_id>},
        dto_field{"roofGroups", &intent::roof_groups, true, omit_member::never, nullptr,
                  &write_dto_sorted<prefab_roof_group, by_id>},
        dto_field{"lights", &intent::lights, true, omit_member::never, nullptr, &write_dto_sorted<prefab_light, by_id>},
        dto_field{"markers", &intent::markers, true, omit_member::never, nullptr,
                  &write_dto_sorted<prefab_marker, by_id>},
        dto_field{"roofs", &intent::roofs, false, omit_member::empty, nullptr,
                  &write_dto_sorted<prefab_reference, reference_order>, true},
        dto_field{"storeys", &intent::storeys, false, omit_member::empty, nullptr,
                  &write_dto_sorted<prefab_storey, by_id>, true},
    };
};

} // namespace prefab_wire

struct building_intent_block::storage {
    prefab_wire::texts strings;
    building_intent_records records;
};

building_intent_block::building_intent_block() : storage_(std::make_unique<storage>()) {}
building_intent_block::~building_intent_block() = default;

const building_intent_records& building_intent_block::data() const noexcept { return storage_->records; }

void building_intent_block::write(form_writer& out) const { prefab_wire::write_dto(out, data()); }

std::unique_ptr<const root_block> read_building_intent(const json_value& value, std::string_view /*path*/) {
    prefab_wire::preflight(value);
    prefab_wire::require_dto<building_intent_records>(value, "$.buildingIntent");
    auto result = std::unique_ptr<building_intent_block>(new building_intent_block);
    const fp::FpScope scope;
    prefab_wire::dto_reading reading{scope, result->storage_->strings};
    result->storage_->records = prefab_wire::read_dto<building_intent_records>(reading, value, "$");
    return result;
}

const building_intent_block* map_root::building_intent() const noexcept {
    const auto found = blocks_.find("buildingIntent");
    return found == blocks_.end() ? nullptr : static_cast<const building_intent_block*>(found->second.get());
}

} // namespace khaoz::worlddata::map
