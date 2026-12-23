#include "program_layouts.hpp"

#include <algorithm>
#include <functional>

namespace khaoz::render {
namespace {

std::vector<std::vector<gfx::layout_element>> reflect_layouts(std::span<const gfx::shader_binding> bindings,
                                                              std::span<const dynamic_uniform> dynamic) {
    constexpr uint32_t set_slots = 32;
    std::array<size_t, set_slots> counts{};
    size_t set_count = 0;
    for (const auto& binding : bindings) {
        if (binding.set >= set_slots)
            throw frame_program_failure{KHAOZ_RENDER_REASON_PROGRAM_MALFORMED};
        ++counts.at(binding.set);
        set_count = std::max(set_count, size_t{binding.set} + 1);
    }

    std::vector<std::vector<gfx::layout_element>> sets(set_count);
    for (size_t slot = 0; slot < sets.size(); ++slot)
        sets[slot].resize(counts.at(slot));
    for (const auto& binding : bindings) {
        auto& set = sets.at(binding.set);
        if (binding.binding >= set.size())
            throw frame_program_failure{KHAOZ_RENDER_REASON_PROGRAM_MALFORMED};
        set[binding.binding] = {binding.kind, binding.stages,
                                std::ranges::binary_search(dynamic, dynamic_uniform{binding.set, binding.binding})};
    }
    return sets;
}

} // namespace

void require_dynamic_uniforms(std::span<const gfx::shader_binding> bindings, std::span<const dynamic_uniform> names) {
    const auto names_uniform = [&](const dynamic_uniform& name) {
        return std::ranges::any_of(bindings, [&](const auto& binding) {
            return binding.kind == gfx::resource_kind::uniform_buffer &&
                   dynamic_uniform{binding.set, binding.binding} == name;
        });
    };
    if (std::ranges::adjacent_find(names, std::ranges::greater_equal{}) != names.end() ||
        !std::ranges::all_of(names, names_uniform))
        throw frame_program_failure{KHAOZ_RENDER_REASON_PROGRAM_MALFORMED};
}

resource_token program_token(program_table& programs, std::string_view id, std::string_view variant) {
    const khaoz_render_program_key key{id.data(), variant.data(), static_cast<uint32_t>(id.size()),
                                       static_cast<uint32_t>(variant.size())};
    khaoz_render_program_refusal refusal{};
    resource_token token{};
    if (const auto status = programs.resolve(&key, token, refusal); status != KHAOZ_OK)
        throw frame_program_failure{status, refusal};
    return token;
}

program_layouts::program_layouts(gfx::device gpu, std::span<const gfx::shader_binding> bindings,
                                 std::span<const dynamic_uniform> dynamic, gfx::layout_handle set_zero) {
    const auto sets = reflect_layouts(bindings, dynamic);
    handles_.reserve(sets.size());
    for (uint32_t slot = 0; slot < sets.size(); ++slot) {
        const auto& elements = sets[slot];
        if (elements.empty())
            empty_slots_.push_back(slot);
        if (slot == 0 && set_zero.id() != 0) {
            handles_.push_back(set_zero);
        } else {
            handles_.push_back(owned_.emplace_back(gpu.create_layout(elements)).borrow());
        }
    }
}

void program_layouts::abandon() noexcept {
    for (auto& layout : owned_)
        layout.abandon();
}

gfx::layout_handle program_layouts::at(uint32_t slot) const {
    if (slot >= handles_.size())
        throw frame_program_failure{KHAOZ_RENDER_REASON_PROGRAM_MALFORMED};
    return handles_[slot];
}

} // namespace khaoz::render
