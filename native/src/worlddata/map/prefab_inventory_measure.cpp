#include "prefab_inventory_count.hpp"

#include "prefab_child_codec.hpp"

#include "common/fp_scope.hpp"

#include <new>
#include <stdexcept>

namespace khaoz::worlddata::map {

prefab_inventory_number measure_prefab_child(const prefab_child& child) noexcept {
    try {
        const fp::FpScope scope;
        std::size_t bytes = 0;
        std::string scratch;
        form_writer writer(scope, scratch, bytes);
        prefab_wire::converter<prefab_child>::write(writer, child);
        writer.flush();
        if (!writer.finite())
            return refusal(refusal_reason::value_nonfinite);
        const auto length = static_cast<std::int64_t>(bytes);
        prefab_wire::require_payload_bytes(length, prefab_wire::max_prefab_payload_bytes);
        return length;
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::bad_variant_access&) {
        return refusal(refusal_reason::operation_kind_unsupported)
            .child_key_kind(child.key.kind)
            .child_key(child.key.key);
    }
}

} // namespace khaoz::worlddata::map
