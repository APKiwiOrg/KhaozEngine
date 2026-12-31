#pragma once

#include "map_text.hpp"
#include "map_write.hpp"
#include "normal_form.hpp"
#include "plant_chunk_view.hpp"

#include <concepts>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

class asset_graph;
struct foliage_paint_target;
struct support_result;

class plant_dependency_parts {
  public:
    template <typename... Fields> void add(std::string_view kind, const Fields&... fields) {
        parts_.emplace_back(join(kind, fields...));
    }

    template <typename... Fields>
    [[nodiscard]] static std::string join(std::string_view kind, const Fields&... fields) {
        std::string part(kind);
        ((part.push_back('|'), append(part, fields)), ...);
        return part;
    }

    void write(form_writer& out);

  private:
    template <std::integral T> static void append(std::string& part, T value) {
        with_signed_decimal(static_cast<std::int64_t>(value), [&](auto text) { part.append(text); });
    }

    static void append(std::string& part, std::string_view value) { part.append(value); }

    std::vector<std::string> parts_;
};

[[nodiscard]] std::string plant_binding_digest(const fp::FpScope& scope, const foliage::binding& binding);
[[nodiscard]] std::string plant_patch_part(patch_key_view key);
[[nodiscard]] std::string plant_patch_identity(patch_key_view key);
[[nodiscard]] std::string plant_face_identity(const support_result& seat);
[[nodiscard]] std::string plant_footprint_part(foliage::rect value);

void describe_plant_support(plant_dependency_parts& parts, const fp::FpScope& scope, const plant_chunk_view& chunk,
                            std::span<const foliage::chunk* const> density,
                            std::span<const foliage_paint_target> paint);
void describe_plant_pose(plant_dependency_parts& parts, std::string_view section, std::string_view kind,
                         std::string_view id, const space_pose& pose);
/// The digest of a chunk that plant_known_off_raster proves off the raster. It prepared nothing.
[[nodiscard]] std::string plant_off_raster_digest(const fp::FpScope& scope, const foliage::layer& layer,
                                                  foliage::coord chunk);
[[nodiscard]] std::string plant_dependency_digest(const fp::FpScope& scope, const plant_chunk_view& chunk,
                                                  const asset_graph& assets, plant_dependency_parts& parts);

} // namespace khaoz::worlddata::map
