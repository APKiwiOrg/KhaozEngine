#include "typed_value.hpp"

#include "root_table.hpp"

#include <algorithm>
#include <cstdint>
#include <limits>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

/// The member "type", which C# finds by its exact name.
std::optional<json_value> discriminator(const json_value& from) {
    std::optional<json_value> found;
    from.for_each_member([&](const raw_text& name, const json_value& value) {
        if (readable_text(name) == "type")
            found = value;
    });
    return found;
}

/// The "type" of a value that the check already took.
std::string checked_type(const json_value& from) {
    const auto type = discriminator(from);
    if (!type)
        refuse_unreadable();
    return readable_text(type->string());
}

bool int32_number(const json_value& from) {
    const auto number = whole_of(from);
    return number && *number >= std::numeric_limits<std::int32_t>::min() &&
           *number <= std::numeric_limits<std::int32_t>::max();
}

const table_choice* choice_named(std::span<const table_choice> choices, std::string_view name) noexcept {
    const auto found = std::ranges::find(choices, name, &table_choice::name);
    return found == choices.end() ? nullptr : &*found;
}

void write_choice(const table_choice& choice, const json_value& from, form_writer& out, value_reading& reading,
                  bool type_first) {
    const auto found = table_members(choice.type, from);
    std::vector<form_writer::member> members;
    // A type that declares "type" itself writes it in its own place.
    const bool declared =
        std::ranges::find(members_of(choice.type), "type", &table_member::name) != members_of(choice.type).end();
    const form_writer::member type{"type", [&out, &choice] { out.text(choice.name); }};
    if (type_first && !declared)
        members.push_back(type);
    write_members(choice.type, found, out, reading, members);
    if (!type_first && !declared)
        members.push_back(type);
    out.object(std::move(members));
}

} // namespace

// MapFeatureConverter names its own refusals and those of the feature's members from the feature itself.
void check_feature(const json_value& from, value_reading& reading) {
    if (from.kind() == json_kind::null)
        return;
    if (from.kind() != json_kind::object)
        refuse_value(reading.path);
    const auto type = discriminator(from);
    if (!type || type->kind() == json_kind::null)
        reject(refusal(reason::schema_value_required).field_path("$.type"));
    if (type->kind() != json_kind::string)
        refuse_value(reading.path);
    const auto name = readable_text(type->string());
    const auto* const engine = choice_named(engine_features(), name);
    const bool registered = reading.feature_types.empty()
                                ? engine != nullptr
                                : std::ranges::find(reading.feature_types, name) != reading.feature_types.end();
    if (!registered)
        reject(
            refusal(reason::document_terrain_feature_unknown).field_path("$.type").actual_text(std::string_view(name)));
    if (engine == nullptr) {
        reading.unknown_feature = true;
        return;
    }
    const auto outer = std::exchange(reading.path, "$");
    check_object(engine->type, from, reading);
    reading.path = outer;
}

void write_feature(const json_value& from, form_writer& out, value_reading& reading) {
    if (from.kind() == json_kind::null)
        return out.null();
    const auto name = checked_type(from);
    const auto* const engine = choice_named(engine_features(), name);
    if (engine == nullptr)
        return out.copy(from);
    write_choice(*engine, from, out, reading, false);
}

void check_shape(const json_value& from, value_reading& reading) {
    if (from.kind() == json_kind::null)
        return;
    if (from.kind() != json_kind::object)
        refuse_value(reading.path);
    const auto type = discriminator(from);
    if (!type)
        refuse_unreadable();
    if (type->kind() != json_kind::string) {
        // C#'s serializer reads a number as an int32 discriminator, which no shape has. It refuses any other
        // value at the member itself.
        if (type->kind() == json_kind::number && int32_number(*type))
            refuse_value(reading.path);
        const path_step step(reading, "type");
        refuse_value(reading.path);
    }
    const auto* const choice = choice_named(shape_choices(), readable_text(type->string()));
    if (choice == nullptr)
        refuse_value(reading.path);
    check_object(choice->type, from, reading);
}

void write_shape(const json_value& from, form_writer& out, value_reading& reading) {
    if (from.kind() == json_kind::null)
        return out.null();
    write_choice(*choice_named(shape_choices(), checked_type(from)), from, out, reading, true);
}

} // namespace khaoz::worlddata::map
