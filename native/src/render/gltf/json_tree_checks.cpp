#include "json_tree_checks.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <utility>
#include <vector>

namespace khaoz::render::gltf {
namespace {

constexpr std::array<std::string_view, 23> known{"EXT_mesh_gpu_instancing",
                                                 "EXT_texture_webp",
                                                 "KHR_animation_pointer",
                                                 "KHR_lights_punctual",
                                                 "KHR_materials_anisotropy",
                                                 "KHR_materials_clearcoat",
                                                 "KHR_materials_diffuse_transmission",
                                                 "KHR_materials_dispersion",
                                                 "KHR_materials_emissive_strength",
                                                 "KHR_materials_ior",
                                                 "KHR_materials_iridescence",
                                                 "KHR_materials_pbrSpecularGlossiness",
                                                 "KHR_materials_sheen",
                                                 "KHR_materials_specular",
                                                 "KHR_materials_transmission",
                                                 "KHR_materials_unlit",
                                                 "KHR_materials_volume",
                                                 "KHR_mesh_quantization",
                                                 "KHR_node_visibility",
                                                 "KHR_texture_basisu",
                                                 "KHR_texture_transform",
                                                 "KHR_xmp_json_ld",
                                                 "MSFT_texture_dds"};

// Recurses at most as deep as the text nests, which the reader has already limited.
class tree_walk {
  public:
    tree_walk(std::span<const std::string_view> used, work_count& work) noexcept : used_(used), work_(work) {}

    void value(json_node node, bool listed) {
        if (node.kind() == value_kind::object)
            object(node, listed);
        else if (node.kind() == value_kind::array)
            node.for_each_element([&](std::size_t, json_node child) { value(child, listed); });
    }

  private:
    void object(json_node node, bool listed) {
        refuse_duplicates(node);
        node.for_each_member([&](std::string_view name, json_node child) {
            if (listed && name == "extensions" && child.kind() == value_kind::object)
                extensions(child);
            else
                value(child, listed && name != "extras");
        });
    }

    // Sorted rather than hashed, so that no choice of names makes this worse than n log n.
    void refuse_duplicates(json_node node) {
        std::vector<std::pair<std::string_view, std::uint32_t>> names;
        names.reserve(node.size());
        node.for_each_member([&](std::string_view name, json_node) {
            names.emplace_back(name, static_cast<std::uint32_t>(names.size()));
        });
        std::uint64_t compared = 0;
        std::sort(names.begin(), names.end(), [&](const auto& left, const auto& right) {
            ++compared;
            return left < right;
        });
        std::uint32_t repeated = 0; // the position of the first member whose name stood before, never 0
        for (std::size_t index = 1; index < names.size(); ++index) {
            ++compared;
            if (names[index - 1].first == names[index].first && (repeated == 0 || names[index].second < repeated))
                repeated = names[index].second;
        }
        work_.compare(compared);
        if (repeated != 0)
            refuse(refusal_reason::json_duplicate_member, {gltf_table::json, 0}, repeated);
    }

    // Every object named extensions is listed, and a known extension may nest further ones.
    void extensions(json_node node) {
        refuse_duplicates(node);
        std::uint32_t position = 0;
        node.for_each_member([&](std::string_view name, json_node child) {
            if (!std::binary_search(used_.begin(), used_.end(), name))
                refuse(refusal_reason::extension_not_listed, {gltf_table::json, 0}, position);
            value(child, known_extension(name));
            ++position;
        });
    }

    std::span<const std::string_view> used_;
    work_count& work_;
};

} // namespace

bool known_extension(std::string_view name) noexcept { return std::binary_search(known.begin(), known.end(), name); }

void check_tree(json_node root, std::span<const std::string_view> used, work_count& work) {
    tree_walk{used, work}.value(root, true);
}

std::size_t nesting_of(std::string_view text) noexcept {
    std::size_t depth = 0;
    std::size_t deepest = 0;
    bool in_string = false;
    for (std::size_t index = 0; index < text.size(); ++index) {
        const char here = text[index];
        if (in_string) {
            if (here == '\\')
                ++index;
            else if (here == '"')
                in_string = false;
        } else if (here == '"') {
            in_string = true;
        } else if (here == '{' || here == '[') {
            deepest = std::max(deepest, ++depth);
        } else if ((here == '}' || here == ']') && depth > 0) {
            --depth;
        }
    }
    return deepest;
}

} // namespace khaoz::render::gltf
