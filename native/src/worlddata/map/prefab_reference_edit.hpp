#pragma once

#include "prefab_remap.hpp"
#include "prefab_walk.hpp"
#include "refusal_error.hpp"

#include <map>
#include <memory_resource>
#include <set>

namespace khaoz::worlddata::map {

struct prefab_remap_storage {
    std::pmr::monotonic_buffer_resource arena;
    bool borrow_geometry = false;
    std::set<std::string, std::less<>> strings;
    std::set<std::string, std::less<>> local_strings;
    std::set<std::string, std::less<>> world_strings;

    [[nodiscard]] std::string_view own(std::string_view text);
    [[nodiscard]] std::string_view scoped(std::string_view text, bool local);
    [[nodiscard]] std::optional<std::string_view> scope(std::string_view text) const noexcept;

    template <typename T> [[nodiscard]] std::span<T> allocate(std::size_t count) {
        static_assert(std::is_trivially_destructible_v<T>);
        if (count == 0)
            return {};
        auto* memory = std::pmr::polymorphic_allocator<T>(&arena).allocate(count);
        std::uninitialized_value_construct_n(memory, count);
        return {memory, count};
    }

    template <typename T> [[nodiscard]] std::span<const T> copy(std::span<const T> source) {
        if (borrow_geometry)
            return source;
        auto output = allocate<T>(source.size());
        std::ranges::copy(source, output.begin());
        return output;
    }

    [[nodiscard]] water_domain copy(water_domain source);
};

struct prefab_remap_draft {
    // GCC keeps the block of a throwing constructor when a member initializer allocates it, so the constructor does.
    prefab_remap_draft() : product(new prefab_child_product) {}

    std::unique_ptr<prefab_child_product> product;

    [[nodiscard]] prefab_remap_storage& storage() const noexcept { return *product->storage_; }
    [[nodiscard]] std::vector<prefab_child>& children() const noexcept { return product->children_; }
};

struct prefab_reference_edit {
    explicit prefab_reference_edit(prefab_remap_storage& storage) : memory(storage) {}
    virtual ~prefab_reference_edit() = default;

    [[nodiscard]] virtual std::string_view text(prefab_path path, std::string_view kind, std::string_view id) = 0;
    [[nodiscard]] virtual std::optional<record_ref> replace_record(prefab_path, std::string_view, record_ref) {
        return {};
    }

    prefab_remap_storage& memory;
};

using prefab_slot_table = std::map<std::string_view, const prefab_reference_slot*, std::less<>>;

[[nodiscard]] prefab_child remap_effective_child(prefab_remap_storage& memory, const prefab_child& child,
                                                 prefab_world_bindings bindings, std::optional<record_ref> parent);

[[nodiscard]] prefab_slot_table index_prefab_remap_slots(std::span<const prefab_reference_slot> slots);
[[nodiscard]] prefab_child_value rewrite_prefab_value(const prefab_child_value& value, prefab_reference_edit& edit);
void set_remapped_definition(prefab_child_value& value, std::string_view id, prefab_remap_storage& memory);
[[nodiscard]] surface_patch retain_remapped_patch(surface_patch_view view);
[[nodiscard]] surface_patch retain_remapped_record(topology_record record, prefab_remap_storage& memory);
[[nodiscard]] std::vector<prefab_reference_slot> remapped_prefab_slots(const prefab_child& child,
                                                                       prefab_remap_storage& memory, bool world);

} // namespace khaoz::worlddata::map
