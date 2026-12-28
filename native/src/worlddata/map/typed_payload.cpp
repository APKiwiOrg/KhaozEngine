#include "payload_reading.hpp"

#include "annotation_rules.hpp"
#include "building_codec.hpp"

#include "common/fp_scope.hpp"

#include <charconv>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

bool matches_ascii(raw_text text, std::string_view expected_text) noexcept {
    if (text.fault != json::text_fault::none)
        return false;
    auto raw = text.raw;
    if (!text.escaped)
        return raw == expected_text;
    for (const char expected : expected_text) {
        if (raw.empty())
            return false;
        if (raw.front() == expected) {
            raw.remove_prefix(1);
            continue;
        }
        if (expected == '/' && raw.starts_with("\\/")) {
            raw.remove_prefix(2);
            continue;
        }
        if (raw.size() < 6 || !raw.starts_with("\\u"))
            return false;
        unsigned int code{};
        const auto parsed = std::from_chars(raw.data() + 2, raw.data() + 6, code, 16);
        if (parsed.ec != std::errc{} || parsed.ptr != raw.data() + 6 || code != static_cast<unsigned int>(expected))
            return false;
        raw.remove_prefix(6);
    }
    return raw.empty();
}

} // namespace

bool carries_typed_payload(std::string_view bytes) noexcept {
    try {
        json::token_reader reader(bytes, {.strict = true});
        if (reader.read() != json::token::start_object || reader.read() != json::token::name)
            return false;
        return matches_ascii({reader.text(), reader.escaped(), reader.fault()}, payload_schema_member);
    } catch (const json::read_error&) {
        return false;
    }
}

void require_typed_schema(const json_value& root, std::string_view schema) {
    if (root.kind() != json_kind::object)
        reject(refusal(reason::schema_object_required).field_path("$").expected_schema(schema));
    json_children members(root);
    const auto first = members.next();
    if (!first || !first->name || !matches_ascii(*first->name, payload_schema_member) ||
        first->value.kind() != json_kind::string || !matches_ascii(first->value.string(), schema))
        reject(refusal(reason::schema_value_required).field_path("$.resourceSchema").expected_schema(schema));
}

payload_result<prefab_light> read_light_payload(payload_source source, payload_claim claim,
                                                const prefab_wire::limits& limits, payload_form form) noexcept {
    if (claim == payload_claim::detect && !carries_typed_payload(source.bytes))
        return opaque_payload{};
    return payload_reading::read<prefab_light>(
        source, limits.payload_bytes, payload_budget::prefab,
        [&](prefab_wire::texts& strings, prefab_light& light, std::string& canonical) {
            const payload_reading input(source.bytes);
            require_typed_schema(input.root, light_schema);
            const auto body = input.root.object_tail();
            prefab_wire::require_payload_bytes(body.compact_size(), prefab_wire::max_prefab_payload_bytes);
            prefab_wire::preflight_payload(body, limits);
            prefab_wire::require_dto<prefab_light>(body, "$");
            const fp::FpScope scope;
            prefab_wire::dto_reading reading{scope, strings};
            light = prefab_wire::read_dto<prefab_light>(reading, body, "$");
            if (const auto error = validate_light(light))
                reject(*error);
            if (light.owner && (light.owner->scope != "Local" || light.owner->id != "$owner"))
                reject(refusal(reason::prefab_light_owner_invalid).field_path("$.owner"));
            if (form == payload_form::omit)
                return;
            write_payload_file(scope, canonical, source.bytes.size(), payload_budget::prefab, [&](form_writer& out) {
                std::vector<form_writer::member> members{{payload_schema_member, [&] { out.text(light_schema); }}};
                prefab_wire::append_dto_members(out, light, members);
                out.object(std::move(members));
            });
        });
}

} // namespace khaoz::worlddata::map
