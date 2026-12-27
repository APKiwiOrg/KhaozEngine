#pragma once

#include "gfx/device.hpp"
#include "resource_registry.hpp"
#include "water_field_lookup.hpp"

#include <map>
#include <optional>
#include <utility>

namespace khaoz::render {

struct water_field {
    resource_token token;
    gfx::texture_handle texels;
    water_field_facts facts;
};

struct water_spectrum {
    resource_token token;
    gfx::buffer_handle amplitudes;
    water_spectrum_facts facts;
};

// The optics fields, bathymetries and spectra packets name. An unpublished one keeps its texels until it is released.
class water_field_store {
  public:
    explicit water_field_store(gfx::device gpu) : gpu_(gpu) {}

    resource_token create(const khaoz_assets_water_optics_desc& desc);
    resource_token create(const khaoz_assets_water_bathymetry_desc& desc);
    resource_token create(const khaoz_assets_water_spectrum_desc& desc);
    void unpublish(resource_token token);
    void read(resource_token token, void* pixels, uint32_t pixel_bytes) const;
    void release(resource_token token);
    void abandon() noexcept;
    void clear() noexcept;

    // The texels of a field until its release, or no texture.
    [[nodiscard]] gfx::texture_handle texels(resource_token token) const noexcept;
    [[nodiscard]] std::optional<water_field> find(khaoz_assets_kind kind, uint64_t caller_key) const noexcept;
    [[nodiscard]] std::optional<water_spectrum> find_spectrum(uint64_t caller_key) const noexcept;
    [[nodiscard]] water_field_lookup lookup() const noexcept;
    // The kind a call that takes any field reports for a token.
    [[nodiscard]] static khaoz_assets_kind kind_of(resource_token token) noexcept;

  private:
    using named_key = std::pair<khaoz_assets_kind, uint64_t>;

    struct texel_source {
        named_key name;
        gfx::texture_desc description;
        uint32_t mode;
        const void* pixels;
        uint32_t pixel_bytes;
    };

    struct entry {
        gfx::owned_handle<gfx::object_kind::texture> texels;
        gfx::texture_desc description;
        named_key name;
        uint32_t mode;
    };

    struct spectrum_entry {
        gfx::owned_handle<gfx::object_kind::buffer> amplitudes;
        water_spectrum_facts facts;
        named_key name;
    };

    resource_token add(const texel_source& source);
    // Holds the name for what the callback loads under its token, unless that fails.
    resource_token publish(const named_key& name, const auto& load);
    [[nodiscard]] std::optional<resource_token> named(khaoz_assets_kind kind, uint64_t caller_key) const noexcept;
    void forget_name(const named_key& name, resource_token token);

    gfx::device gpu_;
    std::map<resource_token, entry> fields_;
    std::map<resource_token, spectrum_entry> spectra_;
    std::map<named_key, resource_token> names_;
};

} // namespace khaoz::render
