#include "embedded_patches.hpp"

#include "surface_refusal_error.hpp"

#include <string>

namespace khaoz::worlddata::map {
namespace {

constexpr std::int64_t max_embedded_patches = 256;

// The one place where an embedded patch is decoded. It waits for the patch reader, which then keeps the
// byte limit of the whole embedding too.
void decode_embedded_patch(const json_value&, std::int32_t) {}

} // namespace

bool check_embedded_patches(const std::optional<json_value>& patches) {
    if (!patches)
        return false;
    constexpr std::string_view path = "$.surfacePatches";
    if (patches->kind() != json_kind::array)
        surface_detail::reject_surface(refusal(refusal_reason::schema_array_required).field_path(path));
    std::int64_t count = 0;
    patches->for_each_element([&](std::size_t, const json_value&) { ++count; });
    if (count > max_embedded_patches)
        surface_detail::reject_surface(refusal(refusal_reason::work_capacity_exceeded)
                                           .field_path(path)
                                           .budget("MaxEmbeddedPatches")
                                           .actual_count(count)
                                           .limit(max_embedded_patches));
    patches->for_each_element([&](std::size_t at, const json_value& patch) {
        const auto index = static_cast<std::int32_t>(at);
        if (patch.kind() != json_kind::object)
            surface_detail::reject_surface(
                refusal(refusal_reason::schema_object_required)
                    .field_path(std::string_view(std::string(path) + '[' + std::to_string(at) + ']'))
                    .index(index));
        decode_embedded_patch(patch, index);
    });
    return count != 0;
}

} // namespace khaoz::worlddata::map
