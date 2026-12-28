#pragma once

#include "asset_checks.hpp"
#include "foliage_batches.hpp"
#include "ground_materials.hpp"
#include "interior_fields.hpp"
#include "khaoz/khaoz_assets.h"
#include "mesh_bounds.hpp"
#include "outline_mesh_lookup.hpp"
#include "rigid_material_image.hpp"
#include "rigid_resources.hpp"
#include "skin_deform.hpp"
#include "skinned_material_sets.hpp"
#include "staged_assets.hpp"
#include "water_fields.hpp"

#include <map>
#include <optional>

namespace khaoz::render {

struct mesh_view {
    resource_token token;
    gfx::buffer_handle vertices;
    gfx::buffer_handle outline_normals;
    gfx::buffer_handle indices;
    uint32_t index_count;
    gfx::index_format index_format;
    gfx::set_handle material_set;
    rigid_material_image material;
    mesh_shadow_bounds shadow_bounds;
    gfx::texture_handle albedo;
    // The area its bounded water covers, or no resource.
    gfx::resource_binding water_domain;
    // Takes the place of the material set and its albedo in a ground mesh.
    ground_surface ground;
    // Foliage over it reads no texture, cutoff or tangent basis.
    bool opaque_foliage{};

    [[nodiscard]] bool cuts_out_shadow() const noexcept { return material.alpha_cutoff > 0.0F && albedo.id() != 0; }
    // Splat ground is terrain, with or without its material. Every other mesh always casts.
    [[nodiscard]] bool casts_shadows(bool terrain_casts) const noexcept {
        return terrain_casts || ground.program != KHAOZ_ASSETS_PROGRAM_GROUND_SPLAT;
    }
};

struct skinned_mesh_view {
    gfx::buffer_handle vertices;
    gfx::buffer_handle indices;
    uint32_t index_count;
    gfx::index_format index_format;
    gfx::set_handle rigid_set;
    gfx::set_handle skinned_set;
    float alpha_cutoff;
    uint32_t bone_count;
    mesh_shadow_bounds bounds;
    const rest_pose* rest; // Lives as long as the mesh.
    gfx::texture_handle albedo;

    [[nodiscard]] bool cuts_out() const noexcept { return alpha_cutoff > 0.0F && albedo.id() != 0; }
};

struct texture_view {
    gfx::texture_handle image;
    gfx::texture_desc description;
};

class asset_store {
  public:
    // While it lives a packet key finds only a mesh, skin or foliage batch that had it when the frame was packed. The
    // key can have moved to another one since, whose counts the frame never saw.
    class packet_hold {
      public:
        packet_hold(asset_store& assets, uint64_t newest) noexcept : assets_(assets) { assets.packet_newest_ = newest; }
        ~packet_hold() { assets_.packet_newest_ = asset_generation_mask; }
        packet_hold(const packet_hold&) = delete;
        packet_hold& operator=(const packet_hold&) = delete;

      private:
        asset_store& assets_;
    };

    asset_store(gfx::device gpu, program_table& programs, rigid_resources& rigid)
        : gpu_(gpu), programs_(programs), rigid_(rigid), skinned_sets_(gpu), water_fields_(gpu), interior_fields_(gpu),
          ground_(gpu, programs), foliage_(gpu), staged_(gpu) {}

    void initialize();
    void abandon() noexcept;
    void clear_completed() noexcept;
    void ensure_material_sets();
    void replace_material_bindings(const rigid_binding_table& bindings);
    resource_token create_texture(const khaoz_assets_texture_desc& desc);
    void unpublish_texture(resource_token token);
    [[nodiscard]] gfx::texture_handle texture_for_packet(uint32_t caller_key) const noexcept;
    resource_token create_grade_look(const khaoz_assets_grade_look_desc& desc);
    void unpublish_grade_look(resource_token token);
    void read_grade_atlas(resource_token token, void* pixels, uint32_t pixel_bytes) const;
    [[nodiscard]] gfx::texture_handle grade_atlas(uint64_t caller_key) const noexcept;
    [[nodiscard]] resource_token grade_look(uint64_t caller_key) const noexcept;
    resource_token create_water_optics(const khaoz_assets_water_optics_desc& desc) {
        return water_fields_.create(desc);
    }
    resource_token create_water_bathymetry(const khaoz_assets_water_bathymetry_desc& desc) {
        return water_fields_.create(desc);
    }
    resource_token create_water_spectrum(const khaoz_assets_water_spectrum_desc& desc) {
        return water_fields_.create(desc);
    }
    [[nodiscard]] water_field_store& water_fields() noexcept { return water_fields_; }
    resource_token create_interior_field(const khaoz_assets_interior_field_desc& desc) {
        return interior_fields_.create(desc);
    }
    [[nodiscard]] interior_field_store& interior_fields() noexcept { return interior_fields_; }
    resource_token create_texture_array(const khaoz_assets_texture_array_desc& desc) {
        return ground_.arrays().create(desc);
    }
    resource_token create_ground_material(const khaoz_assets_ground_material_desc& desc);
    void read_ground(resource_token token, void* bytes, uint32_t byte_count) const;
    void read_array_level(resource_token token, array_level source, void* pixels, uint32_t pixel_bytes) const;
    [[nodiscard]] ground_material_store& ground() noexcept { return ground_; }
    resource_token create_foliage_batch(const khaoz_assets_foliage_batch_desc& desc) { return foliage_.create(desc); }
    [[nodiscard]] foliage_batch_store& foliage() noexcept { return foliage_; }
    resource_token create_material(const khaoz_assets_material_desc& desc);
    resource_token create_mesh(const khaoz_assets_mesh_desc& desc);
    resource_token create_skinned_mesh(const khaoz_assets_skinned_mesh_desc& desc);
    resource_token begin_staged(const khaoz_assets_staged_desc& desc);
    void publish_staged(resource_token token, const khaoz_assets_publish_desc& desc);
    [[nodiscard]] staged_asset_store& staged() noexcept { return staged_; }
    void read_stream(resource_token token, uint32_t stream, void* bytes, uint32_t byte_count) const;
    void set_skinned_bounds(resource_token token, mesh_shadow_bounds bounds);
    resource_token set_anisotropy(int32_t requested);
    void unpublish_mesh(resource_token token);
    void attach_water_domain(resource_token mesh, const void* domain, uint32_t bytes);
    void release(resource_token token);
    // What the water sets of a recording can name of an asset: the domain of a mesh, a field or nothing.
    [[nodiscard]] uint64_t water_resource(resource_token token) const noexcept;
    [[nodiscard]] std::optional<mesh_view> mesh_for_packet(uint64_t caller_key) const;
    // Ground has no material a plant could draw with.
    [[nodiscard]] std::optional<mesh_view> plant_mesh(uint64_t caller_key) const;
    [[nodiscard]] std::optional<mesh_view> mesh(resource_token token) const;
    [[nodiscard]] std::optional<skinned_mesh_view> skinned_mesh_for_packet(uint64_t caller_key) const;
    [[nodiscard]] std::optional<skinned_mesh_view> skinned_mesh(resource_token token) const;
    [[nodiscard]] foliage_batch_view foliage_for_packet(uint64_t caller_key) const noexcept;
    [[nodiscard]] std::optional<texture_view> texture(resource_token token) const;
    [[nodiscard]] outline_mesh_lookup outline_meshes(skinned_mesh_lookup skins) const noexcept;
    [[nodiscard]] static gfx::sampler_desc material_sampling(int32_t requested, bool supported) noexcept;

  private:
    friend class recording_meshes;

    // A token carries its generation below its tag.
    [[nodiscard]] bool in_packet(uint64_t generation) const noexcept {
        return (generation & asset_generation_mask) <= packet_newest_;
    }

    using image_owner = gfx::owned_handle<gfx::object_kind::texture>;
    using buffer_owner = gfx::owned_handle<gfx::object_kind::buffer>;
    using set_owner = gfx::owned_handle<gfx::object_kind::resource_set>;
    using sampler_owner = gfx::owned_handle<gfx::object_kind::sampler>;

    struct texture_entry {
        image_owner image;
        gfx::texture_desc description;
        uint32_t caller_key;
        size_t references{};
    };

    struct grade_look_entry {
        image_owner atlas;
        uint64_t caller_key;
    };

    struct material_generations {
        uint64_t assets;
        uint64_t bindings;

        bool operator==(const material_generations&) const = default;
    };

    struct material_sets {
        rigid_material_set rigid;
        // Empty until a skinned mesh uses the material.
        set_owner skinned;
    };

    struct material_entry {
        std::array<resource_token, 4> maps{};
        float alpha_cutoff{};
        std::array<float, 4> emissive{};
        buffer_owner params;
        material_sets sets;
        material_generations generation{};
        size_t references{};

        [[nodiscard]] bool has_map() const noexcept;
        [[nodiscard]] bool glows() const noexcept { return emissive != std::array<float, 4>{}; }
        // Neither a map, a cutoff nor a glow.
        [[nodiscard]] bool plain() const noexcept {
            return !has_map() && alpha_cutoff == 0.0F && params.borrow().id() == 0;
        }
        [[nodiscard]] bool has_skin() const noexcept { return sets.skinned.borrow().id() != 0; }
    };

    struct mesh_entry {
        buffer_owner vertices;
        buffer_owner outline_normals;
        buffer_owner indices;
        resource_token material;
        uint32_t program;
        uint64_t caller_key;
        uint32_t vertex_count;
        uint32_t index_count;
        gfx::index_format index_format;
        mesh_shadow_bounds shadow_bounds;
        bool opaque_foliage;
        buffer_owner water_domain{};
        uint32_t water_domain_bytes{};
    };

    struct skinned_mesh_entry {
        // Both empty for a view that draws its source's vertices.
        buffer_owner vertices;
        rest_pose rest;
        buffer_owner indices;
        resource_token material;
        resource_token source;
        uint64_t caller_key;
        uint32_t index_count;
        gfx::index_format index_format;
        uint32_t bone_count;
        mesh_shadow_bounds bounds;
        size_t views{};
    };

    struct sampling_retirement {
        sampler_owner sampler;
        std::vector<set_owner> sets;
    };

    // A staged mesh is older than its key, so a key has a number of its own.
    struct mesh_name {
        resource_token token;
        uint64_t given;
    };

    struct held_stream {
        gfx::buffer_handle buffer{};
        uint64_t size{};
    };

    [[nodiscard]] static gfx::texture_desc describe_texture(const khaoz_assets_texture_desc& desc,
                                                            stream_source source);
    // The material without its params and sets.
    [[nodiscard]] material_entry describe_material(const khaoz_assets_material_desc& desc) const;
    static void require_mesh_streams(const khaoz_assets_mesh_desc& desc, stream_source source);
    [[nodiscard]] static held_stream stream_of(const mesh_entry& mesh, uint32_t stream) noexcept;
    [[nodiscard]] held_stream instances_of(resource_token batch, uint32_t stream) const;
    void keep_material(resource_token token, material_entry& material);
    void require_ground_arrays(const khaoz_assets_ground_material_desc& desc) const;
    [[nodiscard]] const mesh_name* packet_mesh_name(uint64_t key) const noexcept {
        const auto found = mesh_keys_.find(key);
        return found != mesh_keys_.end() && in_packet(found->second.given) ? &found->second : nullptr;
    }
    [[nodiscard]] std::map<uint64_t, mesh_name>::iterator claim_mesh_key(uint64_t key, resource_token token);
    resource_token begin_texture(const khaoz_assets_texture_desc& desc);
    void require_texture_key(uint32_t key) const;
    resource_token keep_texture(uint32_t key, image_owner image, const gfx::texture_desc& description);
    void forget_texture_key(const texture_entry& entry, resource_token token);
    resource_token begin_material(const khaoz_assets_material_desc& desc);
    resource_token begin_mesh(const khaoz_assets_mesh_desc& desc, uint32_t water_domain_bytes);
    resource_token begin_texture_array(const khaoz_assets_texture_array_desc& desc);
    resource_token begin_ground_material(const khaoz_assets_ground_material_desc& desc);
    resource_token begin_foliage_batch(const khaoz_assets_foliage_batch_desc& desc);
    void publish_material(resource_token token, const khaoz_assets_publish_desc& desc);
    void publish_ground_material(resource_token token, const khaoz_assets_publish_desc& desc);
    void publish_foliage_batch(resource_token token, const khaoz_assets_publish_desc& desc);
    void publish_mesh(resource_token token, const khaoz_assets_publish_desc& desc);
    [[nodiscard]] buffer_owner upload(gfx::buffer_usage usage, const void* bytes, uint32_t size) const;
    [[nodiscard]] rigid_material_bindings material_bindings(const material_entry& material) const;
    [[nodiscard]] gfx::texture_handle albedo_of(const material_entry& material) const;
    [[nodiscard]] material_sets create_material_sets(const material_entry& material, gfx::sampler_handle sampler,
                                                     const rigid_binding_table& bindings);
    [[nodiscard]] sampler_owner create_material_sampler(int32_t requested) const;
    [[nodiscard]] gfx::sampler_handle sampler_or_linear(const sampler_owner& sampler) const;
    void release_grade_look(resource_token token);
    void forget_grade_key(const grade_look_entry& look, resource_token token);
    void release_texture(resource_token token);
    void release_material(resource_token token);
    void release_mesh(resource_token token);
    void release_skinned_mesh(resource_token token);
    void release_sampling(resource_token token);
    void unpublish_skinned_mesh(resource_token token);
    void forget_key(const mesh_entry& mesh, resource_token token);
    void forget_skin_key(const skinned_mesh_entry& mesh, resource_token token);

    gfx::device gpu_;
    program_table& programs_;
    rigid_resources& rigid_;
    skinned_material_sets skinned_sets_;
    bool supports_anisotropy_{};
    int32_t anisotropy_{16};
    uint64_t asset_generation_{};
    material_generations material_set_generation_{};
    sampler_owner material_sampler_;
    std::map<resource_token, texture_entry> textures_;
    std::map<uint32_t, resource_token> texture_keys_;
    std::map<resource_token, grade_look_entry> grade_looks_;
    std::map<uint64_t, resource_token> grade_keys_;
    std::map<resource_token, material_entry> materials_;
    std::map<resource_token, mesh_entry> meshes_;
    std::map<uint64_t, mesh_name> mesh_keys_;
    std::map<resource_token, skinned_mesh_entry> skins_;
    std::map<uint64_t, resource_token> skin_keys_;
    std::map<resource_token, sampling_retirement> retired_sampling_;
    water_field_store water_fields_;
    interior_field_store interior_fields_;
    ground_material_store ground_;
    foliage_batch_store foliage_;
    staged_asset_store staged_;
    uint64_t packet_newest_{asset_generation_mask};
};

} // namespace khaoz::render
