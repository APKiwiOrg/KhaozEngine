#pragma once

#include "animations.hpp"
#include "coverage_source.hpp"
#include "document.hpp"
#include "khaoz/khaoz_gltf.h"
#include "skinned_geometry.hpp"
#include "weld_mesh.hpp"

#include <cstdint>
#include <optional>
#include <vector>

namespace khaoz::render::gltf::ffi {

struct build_result {
    khaoz_gltf_counts counts{};
    std::vector<rigid_mesh> rigid;
    std::vector<skinned_part> skinned;
    std::vector<std::vector<uint32_t>> indices_only;
    std::vector<khaoz_gltf_part> parts;
    std::vector<skin_rig> skin_rigs;
    std::vector<khaoz_gltf_rig> rigs;
    std::vector<khaoz_gltf_range> node_names;
    std::vector<animation_clip> animations;
    std::vector<khaoz_gltf_clip> clips;
    std::vector<khaoz_gltf_named_node> named_nodes;
    std::vector<coverage_source> coverage_sources;
    std::vector<khaoz_gltf_coverage> coverage;
    std::vector<khaoz_gltf_coverage_material> coverage_materials;
    std::vector<uint8_t> text;

    void add_rigid(uint32_t kind, rigid_mesh mesh, std::optional<material_index> material = {});
    void add_skin(uint32_t kind, skinned_part mesh);
    void add_indices(std::vector<uint32_t> indices);
    void add_rig(uint32_t kind, skin_rig rig);
    void add_coverage(uint32_t kind, coverage_source source);
    void add_named_nodes(const loaded_document& document, fp::runtime_math math);
    void add_clips(const loaded_document& document, work_count& work);

    void read(const khaoz_gltf_buffers& buffers) const;

  private:
    [[nodiscard]] khaoz_gltf_range add_text(std::string_view value);
};

[[nodiscard]] build_result build(const loaded_document& document, const khaoz_gltf_build_desc& desc);

} // namespace khaoz::render::gltf::ffi
