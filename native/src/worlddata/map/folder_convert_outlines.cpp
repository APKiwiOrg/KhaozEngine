#include "folder_convert_outlines.hpp"

#include "effective_attachments.hpp"
#include "folder_convert_rows.hpp"
#include "prefab_reference_edit.hpp"
#include "prefab_value_codec.hpp"

#include <algorithm>
#include <array>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map::conversion {
namespace {

constexpr std::size_t pin_chars = 64;

std::string pin_of(const topology_record& record, patch_key_view anchor, const effective_transform& pose) {
    prefab_child child{
        {"Record", record.id}, prefab_record_child{retain_remapped_record(record), anchor}, {{}, 0, 1}, {}, "Record"};
    return captured_descriptor_digest(std::move(child), pose);
}

} // namespace

void moved_outlines::add(const topology_record& record, patch_key_view from, const standalone_transform* transform) {
    const auto& outline = std::get<space_footprint>(record.value);
    const auto to = outline.lattice;
    charge(budget_, from.surface_id.size() + to.surface_id.size() + 2 * (pin_chars + 1) + 2);
    moved_outline row{{std::string(from.surface_id), from.slot_x, from.slot_z},
                      {std::string(to.surface_id), to.slot_x, to.slot_z},
                      {},
                      {}};
    if (transform != nullptr) {
        // The digest writes the record once for each pin, and a cell takes at most five characters.
        const budget_room work(budget_, 32'768 + 32 * outline.slot_cells.size());
        try {
            row.old_pin = pin_of(record, from, transform->pose);
            row.new_pin = pin_of(record, to, transform->pose);
        } catch (const refusal_error& error) {
            unreadable(error.detail, "footprint", record.id);
        }
        row.intact = transform->source_digest == *row.old_pin;
        stale_pins_ += row.intact ? 0 : 1;
    }
    if (!rows_.try_emplace(std::pmr::string(record.id, rows_.get_allocator()), std::move(row)).second)
        refuse(convert_fault::duplicate_name, "Record", record.id);
}

const moved_outline* moved_outlines::find(std::string_view id) const {
    const auto found = rows_.find(id);
    return found == rows_.end() ? nullptr : &found->second;
}

std::string_view rows::attachment_row(std::string_view row) {
    if (outlines_.empty())
        return row;
    const canonical_object attachment(row);
    if (attachment.is_true("retired"))
        return row;
    const auto moved = [&](std::string_view child) {
        const canonical_object fields(child);
        return field(fields.at("localChild"), "kind") == R"("Record")"
                   ? outlines_.find(canonical_decoded(fields.at("worldId")))
                   : nullptr;
    };
    const auto children = items(attachment.at("children"));
    if (std::ranges::none_of(children, moved))
        return row;
    const auto placement = attachment.at("placementId");
    const budget_room work(budget, 3 * row.size() + 256);
    const auto list = keep(text_of(scope, [&](form_writer& out) {
        out.array([&] {
            for (const auto child : children) {
                const auto* outline = moved(child);
                out.encoded(outline == nullptr ? child : attached_outline(child, *outline, placement));
            }
        });
    }));
    return replaced(row, std::array{canonical_member{"children", list}});
}

std::string_view rows::attached_outline(std::string_view child, const moved_outline& outline,
                                        std::string_view placement) {
    const canonical_object fields(child);
    const auto key_text = [&](const surface_page_key& key) {
        return text_of(scope,
                       [&](form_writer& out) { prefab_wire::converter<patch_key_view>::write(out, key.view()); });
    };
    const budget_room keys(budget, 6 * (outline.from.surface_id.size() + outline.to.surface_id.size()) + 256);
    if (!outline.intact || canonical_decoded(fields.at("sourceDigest")) != outline.old_pin ||
        fields.find("anchor") != key_text(outline.from))
        refuse_target(convert_fault::broken_attachment, {"attachment", placement},
                      {R"("Record")", fields.at("worldId")});
    const auto pin = "\"" + outline.new_pin + "\"";
    const auto anchor = key_text(outline.to);
    return replaced(child, std::array{canonical_member{"anchor", anchor}, canonical_member{"sourceDigest", pin}});
}

std::string_view rows::transform_row(std::string_view row) {
    if (outlines_.empty())
        return row;
    const canonical_object transform(row);
    if (transform.at("kind") != R"("Record")")
        return row;
    const auto* outline = outlines_.find(canonical_decoded(transform.at("ownerId")));
    if (outline == nullptr || !outline->intact)
        return row;
    const auto pin = "\"" + outline->new_pin + "\"";
    return replaced(row, std::array{canonical_member{"sourceDigest", pin}});
}

} // namespace khaoz::worlddata::map::conversion
