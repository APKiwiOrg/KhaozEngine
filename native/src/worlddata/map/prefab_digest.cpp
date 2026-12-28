#include "prefab_digest.hpp"

#include "prefab_child_codec.hpp"
#include "root_surfaces.hpp"

#include "common/fp_scope.hpp"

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
