#include "objects_channel.hpp"

#include "channel_text.hpp"
#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"
#include "manifest.hpp"
#include "placement.hpp"
#include "row_tally.hpp"

#include <cstddef>
#include <cstdint>
#include <map>
#include <memory>
#include <string>
#include <vector>

namespace khaoz::worlddata::tiles {
namespace {

struct object_rows {
    std::vector<object_row> rows;
    std::vector<std::uint8_t> text;
    objects_channel channel;

    object_rows(std::uint64_t generation, tile_origin origin) noexcept : channel{generation, origin, {}, {}} {}
    object_rows(const object_rows&) = delete;
    object_rows& operator=(const object_rows&) = delete;
};

/// Stores each key once, for all the objects that name it.
class key_texts {
  public:
    explicit key_texts(std::vector<std::uint8_t>& bytes) noexcept : text_(bytes) {}

    text_range range_of(const nullable_manifest_text& key) {
        if (!key)
            return {};
        const auto [found, added] = ranges_.try_emplace(required_row(ordinal_key(*key)));
        if (added)
            found->second = add_units(text_, found->first);
        return found->second;
    }

  private:
    row_tally<std::uint8_t> text_;
    std::map<std::u16string, text_range> ranges_;
};

/// Stops at the first failure.
void add_objects(const fp::FpScope& scope, const product_view& view, const region_block& body, std::int32_t plane,
                 object_rows& into, product_outcome& outcome) {
    key_texts keys(into.text);
    for (std::size_t slot = 0; slot < body.objects.size(); ++slot) {
        const auto* object = object_at(body, slot, outcome);
        if (!object)
            return;
        if (object->plane != plane)
            continue;
        object_row row{};
        row.object_slot = narrow_count(slot);
        row.object_id = object->id;
        row.archetype_key = keys.range_of(object->archetype_id);
        row.anchor_tile = {object->x, object->z, object->plane};
        row.raw_rotation = object->rotation;
        if (const auto* archetype = find_archetype(*view.catalog, object->archetype_id))
            row.placement = resolved_placement(scope, view, {*archetype, *object}, into.channel.origin, outcome);
        if (outcome.failed())
            return;
        into.rows.push_back(row);
    }
}

} // namespace

std::shared_ptr<const objects_channel> build_objects_channel(const fp::FpScope& scope, const product_view& view,
                                                             std::uint64_t generation, region_coord region,
                                                             std::int32_t plane, product_outcome& outcome) {
    const auto built = std::make_shared<object_rows>(generation, region_origin(view, region));
    if (const auto* body = view.resident(region))
        add_objects(scope, view, *body, plane, *built, outcome);
    if (outcome.failed())
        return nullptr;
    built->rows.shrink_to_fit();
    built->text.shrink_to_fit();
    built->channel.objects = built->rows;
    built->channel.text_utf16le = built->text;
    return {built, &built->channel};
}

} // namespace khaoz::worlddata::tiles
