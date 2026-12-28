#include "prefab_set.hpp"

#include "map_root.hpp"
#include "map_write.hpp"
#include "prefab_child_codec.hpp"
#include "root_digest.hpp"

#include "common/fp_scope.hpp"

namespace khaoz::worlddata::map {
namespace prefab_wire {
namespace {

struct positive_id {
    std::optional<std::int64_t> number;
};

struct binding_row {
    prefab_child_key child;
    std::string_view world_id;
    positive_id numeric_id;
    bool removed;
};

constexpr auto by_child = [](const auto& row) { return std::array{row.child.kind, row.child.key}; };
constexpr auto by_transfer = [](const auto& row) {
    return std::array{row.instance_id, row.binding.child.kind, row.binding.child.key};
};
constexpr auto by_attachment_child = [](const auto& row) {
    return std::array{row.local_child.kind, row.local_child.key};
};
constexpr auto by_attachment = [](const auto& row) { return std::array{row.placement_id, row.kind, row.resource_id}; };

const prefab_child* replacement(const prefab_override& value) {
    const auto* change = &value;
    while (const auto* remove = std::get_if<prefab_remove_override>(&change->value)) {
        if (!remove->previous)
            return nullptr;
        change = remove->previous.get();
    }
    if (const auto* replace = std::get_if<prefab_replace_override>(&change->value))
        return replace->value.get();
    if (const auto* add = std::get_if<prefab_add_override>(&change->value))
        return add->value.get();
    return nullptr;
}

bool changes_on_clone(const prefab_instance& row) {
    return std::ranges::any_of(row.overrides, [](const auto& change) {
        const auto* child = replacement(change);
        return child != nullptr && needs_native_roundtrip(*child);
    });
}

std::string_view attachment_kind(const json_value& value, std::string_view path) {
    constexpr std::array<std::string_view, 2> kinds{"Support", "Light"};
    return exact_enum(value, kinds, "MapPrefabAttachmentKind", path);
}

} // namespace

template <> struct converter<positive_id> {
    static positive_id read(dto_reading&, const json_value& value, std::string_view) {
        if (value.kind() == json_kind::null)
            return {};
        return {numeric_id_of(value, false)};
    }
    static void write(form_writer& out, const positive_id& value) {
        if (value.number)
            with_signed_decimal(*value.number, [&](std::string_view text) { out.text(text); });
        else
            out.null();
    }
};

template <> struct dto<binding_row> {
    static constexpr auto fields = std::tuple{
        dto_field{"child", &binding_row::child},
        dto_field{"worldId", &binding_row::world_id},
        dto_field{"numericId", &binding_row::numeric_id},
        dto_field{"removed", &binding_row::removed},
    };
};

template <> struct converter<prefab_binding> {
    static void require(const json_value& value, std::string_view path) { require_dto<binding_row>(value, path); }
    static prefab_binding read(dto_reading& reading, const json_value& value, std::string_view path) {
        const auto row = read_dto<binding_row>(reading, value, path);
        return {row.child, row.world_id, row.numeric_id.number, row.removed};
    }
    static void write(form_writer& out, const prefab_binding& value) {
        write_dto(out, binding_row{value.child, value.world_id, {value.numeric_id}, value.removed});
    }
};

template <> struct dto<prefab_bindings> {
    static constexpr auto fields = std::tuple{
        dto_field{"entries", &prefab_bindings::entries, true, omit_member::never, nullptr,
                  &write_dto_sorted<prefab_binding, by_child>},
    };
};

template <> struct dto<prefab_binding_transfer> {
    static constexpr auto fields = std::tuple{
        dto_field{"instanceId", &prefab_binding_transfer::instance_id},
        dto_field{"binding", &prefab_binding_transfer::binding},
        dto_field{"retired", &prefab_binding_transfer::retired, false, omit_member::default_value, nullptr, nullptr,
                  true},
    };
};

template <> struct dto<prefab_attachment_child> {
    static constexpr auto fields = std::tuple{
        dto_field{"localChild", &prefab_attachment_child::local_child},
        dto_field{"worldId", &prefab_attachment_child::world_id},
        dto_field{"anchor", &prefab_attachment_child::anchor},
        dto_field{"ownerLocalPose", &prefab_attachment_child::owner_local_pose},
        dto_field{"sourceDigest", &prefab_attachment_child::source_digest},
    };
};

template <> struct dto<prefab_attachment_transfer> {
    using transfer = prefab_attachment_transfer;
    static constexpr auto fields = std::tuple{
        dto_field{"placementId", &transfer::placement_id},
        dto_field{"resourceId", &transfer::resource_id},
        dto_field{"resourceSha256", &transfer::resource_sha256},
        dto_field{"kind", &transfer::kind, true, omit_member::never, &attachment_kind},
        dto_field{"children", &transfer::children, true, omit_member::never, nullptr,
                  &write_dto_sorted<prefab_attachment_child, by_attachment_child>},
        dto_field{"retired", &transfer::retired, false, omit_member::default_value},
    };
};

template <> struct dto<prefab_instance> {
    using instance = prefab_instance;
    static constexpr auto fields = std::tuple{
        dto_field{"id", &instance::id},
        dto_field{"resourceId", &instance::resource_id},
        dto_field{"resourceSha256", &instance::resource_sha256},
        dto_field{"transform", &instance::transform},
        dto_field{"parentSpace", &instance::parent_space, false, omit_member::absent},
        dto_field{"bindings", &instance::bindings},
        dto_field{"overrides", &instance::overrides, true, omit_member::never, nullptr,
                  &write_dto_sorted<prefab_override, by_child>},
        dto_field{"removed", &instance::removed, false, omit_member::default_value, nullptr, nullptr, true},
        dto_field{"unpacked", &instance::unpacked, false, omit_member::default_value, nullptr, nullptr, true},
    };
};

template <> struct dto<prefab_set_records> {
    using set = prefab_set_records;
    static constexpr auto fields = std::tuple{
        dto_field{"payloadVersion", &set::payload_version},
        dto_field{"expansionVersion", &set::expansion_version},
        dto_field{"instances", &set::instances, true, omit_member::never, nullptr,
                  &write_dto_sorted<prefab_instance, by_id>},
        dto_field{"transfers", &set::transfers, true, omit_member::never, nullptr,
                  &write_dto_sorted<prefab_binding_transfer, by_transfer>},
        dto_field{"attachments", &set::attachments, false, omit_member::empty, nullptr,
                  &write_dto_sorted<prefab_attachment_transfer, by_attachment>, true},
    };
};

prefab_set_records read_set(const json_value& value, std::string_view path, texts& strings) {
    preflight_collections(value);
    require_dto<prefab_set_records>(value, path);
    const fp::FpScope scope;
    dto_reading reading{scope, strings};
    return read_dto<prefab_set_records>(reading, value, "$");
}

bool needs_clone(const prefab_set_records& value) { return std::ranges::any_of(value.instances, changes_on_clone); }

void write_clone(form_writer& out, const prefab_set_records& value) {
    // MapTiledFile.GlobalsOnly clones the written set. Its child converter writes the key's kind.
    const fp::FpScope scope;
    std::string canonical;
    form_writer writer(scope, canonical, member_order::written);
    write_dto(writer, value);
    if (!writer.finite())
        return write_dto(out, value);
    require_payload_bytes(static_cast<std::int64_t>(canonical.size()), max_prefab_payload_bytes);
    texts strings;
    json::token_reader reader(canonical);
    const json_spans spans(reader);
    const auto clone = read_set(json_value::document(canonical, &spans), "$", strings);
    write_dto(out, clone);
}

} // namespace prefab_wire

struct prefab_set_block::storage {
    prefab_wire::texts strings;
    prefab_set_records records;
    std::int64_t submitted_bytes = 0;
};

prefab_set_block::prefab_set_block() : storage_(std::make_unique<storage>()) {}
prefab_set_block::~prefab_set_block() = default;

const prefab_set_records& prefab_set_block::data() const noexcept { return storage_->records; }

void prefab_set_block::check_copy_size(std::int64_t limit) const {
    constexpr std::int64_t copy_expansion = 64;
    if (storage_->submitted_bytes <= limit / copy_expansion)
        return;
    const fp::FpScope scope;
    std::size_t bytes = 0;
    std::string buffer;
    form_writer counter(scope, buffer, bytes);
    prefab_wire::write_dto(counter, data());
    if (!counter.finite())
        return;
    counter.flush();
    prefab_wire::require_payload_bytes(static_cast<std::int64_t>(bytes), limit);
}

void prefab_set_block::write(form_writer& out) const {
    try {
        if (out.order() == member_order::ordinal) {
            check_copy_size(prefab_wire::max_prefab_payload_bytes);
            if (prefab_wire::needs_clone(data()))
                return prefab_wire::write_clone(out, data());
        }
        prefab_wire::write_dto(out, data());
    } catch (const refusal_error& error) {
        if (error.detail.reason == refusal_reason::out_of_memory)
            throw;
        throw digest_refusal_error{error.detail};
    } catch (const json::read_error&) {
        throw digest_refusal_error{refusal(refusal_reason::schema_malformed)};
    }
}

std::unique_ptr<const root_block> read_prefab_set(const json_value& value, std::string_view /*path*/) {
    const auto submitted_bytes = value.compact_size();
    prefab_wire::require_payload_bytes(submitted_bytes, prefab_wire::max_prefab_payload_bytes);
    auto result = std::unique_ptr<prefab_set_block>(new prefab_set_block);
    result->storage_->submitted_bytes = submitted_bytes;
    result->storage_->records = prefab_wire::read_set(value, "$.prefabs", result->storage_->strings);
    return result;
}

const prefab_set_block* map_root::prefabs() const noexcept {
    const auto found = blocks_.find("prefabs");
    return found == blocks_.end() ? nullptr : static_cast<const prefab_set_block*>(found->second.get());
}

} // namespace khaoz::worlddata::map
