#include "foliage_patches.hpp"

#include "common/fp_scope.hpp"
#include "foliage_layout_kernel.hpp"

#include <array>

namespace khaoz::render::producers {
namespace {

struct array_source : foliage_input {
    [[nodiscard]] const khaoz_producers_foliage_instance& instance(uint32_t at) const noexcept { return instances[at]; }

    [[nodiscard]] std::array<double, 2> root(uint32_t at, const khaoz_producers_foliage_instance& row) const noexcept {
        if (roots)
            return {roots[size_t{at} * 2], roots[size_t{at} * 2 + 1]};
        return {anchor_x + row.transform[12], anchor_z + row.transform[14]};
    }

    template <class Visit> foliage_kernel::refusal<uint32_t> walk(Visit visit) const {
        for (uint32_t at = 0; at < instances.size(); ++at)
            if (const auto reason = visit(at); reason != KHAOZ_PRODUCERS_FOLIAGE_REASON_NONE)
                return {reason, at};
        return {};
    }
};

} // namespace

khaoz_producers_foliage_refusal lay_out_foliage(const fp::FpScope& scope, const foliage_input& input,
                                                foliage_layout& layout) {
    const auto refused = foliage_kernel::lay_out_foliage(
        scope, array_source{input}, static_cast<uint32_t>(input.instances.size()), layout.input_order, layout.patches);
    return {refused.reason, refused.input};
}

void pack_foliage(const fp::FpScope& scope, const foliage_input& input, std::span<const uint32_t> order,
                  khaoz_producers_foliage_packed* packed) noexcept {
    foliage_kernel::pack_foliage(scope, array_source{input}, order, packed);
}

} // namespace khaoz::render::producers
