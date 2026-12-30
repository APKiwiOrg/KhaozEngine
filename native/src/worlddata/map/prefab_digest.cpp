#include "prefab_digest.hpp"

#include "prefab_child_codec.hpp"
#include "prefab_reuse.hpp"
#include "root_surfaces.hpp"

#include "common/fp_scope.hpp"

#include <bit>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

template <typename Write> prefab_digest_result digest(std::string_view domain, Write write) noexcept {
    try {
        constexpr std::array terminator{std::byte{0}};
        const fp::FpScope scope;
        sha256_stream sink;
        sink.append(std::as_bytes(std::span(domain)));
        sink.append(terminator);
        std::string buffer;
        form_writer out(scope, buffer, member_order::written, sink);
        write(out);
        if (!out.finite())
            return refusal(refusal_reason::value_nonfinite);
        out.flush();
        return hex_text(sink.digest());
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::bad_variant_access&) {
        return refusal(refusal_reason::operation_kind_unsupported);
    }
}

} // namespace

const prefab_child_fact* prefab_reuse::find(prefab_child_key key) const noexcept {
    const prefab_fact_key id{key.kind, key.key};
    if (changed.contains(id))
        return nullptr;
    const auto found = facts.find(id);
    return found == facts.end() ? nullptr : &found->second;
}

prefab_child_fact capture_prefab_child_fact(const prefab_child& child) {
    const fp::FpScope scope;
    std::string text;
    form_writer writer(scope, text, member_order::written);
    prefab_wire::converter<prefab_child>::write(writer, child);
    writer.flush();
    if (!writer.finite())
        reject(refusal(refusal_reason::value_nonfinite));
    constexpr std::string_view domain{"kemap/prefab-child/1\0", 21};
    sha256_stream sink;
    sink.append(std::as_bytes(std::span(domain)));
    sink.append(std::as_bytes(std::span(text)));
    auto usage = prefab_wire::measure_collections(json_value::document(text));
    const auto& pose = child.local_transform;
    const bool identity = std::bit_cast<std::uint32_t>(pose.position.x) == 0 &&
                          std::bit_cast<std::uint32_t>(pose.position.y) == 0 &&
                          std::bit_cast<std::uint32_t>(pose.position.z) == 0 &&
                          std::bit_cast<std::uint32_t>(pose.yaw_radians) == 0 && pose.scale == 1;
    return {hex_text(sink.digest()), text.size(), usage, identity};
}

prefab_definition_facts capture_prefab_definition(const prefab_asset& asset) {
    prefab_definition_facts result;
    for (const auto& child : asset.children)
        result.emplace(prefab_fact_key{child.key.kind, child.key.key}, capture_prefab_child_fact(child));
    for (const auto& row : asset.materialized_attachments)
        for (const auto& child : row.children) {
            auto& fact = result.at({child.child.kind, child.child.id});
            if (!fact.identity_pose)
                continue;
            auto written = prefab_frame_digest(fact.digest, row.placement_frame, child.owner_local_pose);
            if (const auto* error = std::get_if<refusal>(&written))
                reject(*error);
            fact.frame_digest = std::get<std::string>(std::move(written));
        }
    return result;
}

prefab_reuse reuse_prefab_children(const prefab_asset& asset, std::span<const prefab_override> overrides,
                                   const prefab_definition_facts& facts) {
    prefab_reuse reuse{facts, {}};
    for (const auto& row : overrides)
        if (!std::holds_alternative<prefab_remove_override>(row.value) ||
            std::get<prefab_remove_override>(row.value).previous)
            reuse.changed.emplace(row.child.kind, row.child.key);
    // Captured children are normalized by reconciliation, even when the override targets another child.
    for (const auto& row : asset.materialized_attachments)
        for (const auto& captured : row.children)
            if (const auto* fact = reuse.find({captured.child.kind, captured.child.id});
                fact != nullptr && !fact->identity_pose)
                reuse.changed.emplace(captured.child.kind, captured.child.id);
    return reuse;
}

prefab_digest_result prefab_child_digest(const prefab_child& child) noexcept {
    return digest("kemap/prefab-child/1",
                  [&](form_writer& out) { prefab_wire::converter<prefab_child>::write(out, child); });
}

prefab_digest_result effective_world_frame_digest(std::string_view descriptor, effective_transform frame) noexcept {
    return digest("kemap/effective-world-frame/1", [&](form_writer& out) {
        out.object({{"descriptor", [&] { out.text(descriptor); }},
                    {"frame", [&] { prefab_wire::write_effective_transform(out, frame); }}});
    });
}

prefab_digest_result effective_roof_digest(const prefab_reference& roof) noexcept {
    return digest("kemap/effective-roof/1", [&](form_writer& out) {
        out.object({{"scope", [&] { out.text(roof.scope); }},
                    {"kind", [&] { out.text(roof.kind); }},
                    {"id", [&] { out.text(roof.id); }}});
    });
}

prefab_digest_result prefab_frame_digest(std::string_view source_digest, const effective_transform& placement_frame,
                                         const effective_transform& owner_local_pose) noexcept {
    return digest("kemap/effective-frame/1", [&](form_writer& out) {
        out.object({{"sourceDigest", [&] { out.text(source_digest); }},
                    {"placementFrame", [&] { prefab_wire::write_effective_transform(out, placement_frame); }},
                    {"ownerLocalPose", [&] { prefab_wire::write_effective_transform(out, owner_local_pose); }}});
    });
}

} // namespace khaoz::worlddata::map
