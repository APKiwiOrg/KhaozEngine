#pragma once

#include "effective_source_input.hpp"
#include "prefab_records.hpp"
#include "root_surfaces.hpp"

#include <map>
#include <set>

namespace khaoz::worlddata::map {

struct effective_child;
struct effective_authored_patch;

struct effective_patch_before {
    bool operator()(patch_key_view a, patch_key_view b) const noexcept { return key_compare(a, b) < 0; }
};

struct effective_patch_payload {
    [[nodiscard]] std::uint64_t row_bytes() const noexcept;

    /// The patches of placed buildings. Their arrays stand in the arena of the names or in the assets.
    std::vector<surface_patch> generated;
    /// The records of the patches that took more of them.
    std::vector<std::vector<topology_record>> records;
    std::vector<std::string> digests;
    std::vector<effective_patch_input> rows;
};

struct effective_patch_storage {
    void add_surface(const prefab_surface_child& child);
    void add_record(const effective_child& child);
    void add_authored(const map_root& root);
    void add_authored(std::span<const effective_authored_patch> selected);
    void seal_generated();
    [[nodiscard]] effective_patch_payload finish() &&;
    [[nodiscard]] std::vector<patch_digest> surface(std::string_view id) const;

  private:
    void put_authored(const surface_patch& patch, const patch_digest_result* known,
                      const held_record_ids* held = nullptr);
    struct patch_row {
        const surface_patch* source = nullptr;
        const held_record_ids* held = nullptr;
        std::vector<topology_record> records;
        std::optional<surface_patch> installed;
        digest256 hash{};
        std::string digest;
    };

    std::map<patch_key_view, patch_row, effective_patch_before> patches_;
    std::set<std::string_view> record_ids_;
};

} // namespace khaoz::worlddata::map
