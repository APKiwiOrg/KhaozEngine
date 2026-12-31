#pragma once

#include "map_random_edit_digests.hpp"

#include "worlddata/map/folder_page_set.hpp"
#include "worlddata/map/folder_pages.hpp"
#include "worlddata/map/folder_settings.hpp"
#include "worlddata/map/foliage.hpp"

#include <map>
#include <memory>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {
class form_writer;
class scene_generation;
class verified_assets;
} // namespace khaoz::worlddata::map

namespace map_random {

struct plant_window_digests {
    std::string settings;
    std::string density;
    std::string far_homes;
    std::string rows;
    std::string owner_solid;
};

class pages {
  public:
    pages(std::span<const khaoz::worlddata::map::written_file> files,
          const std::shared_ptr<const khaoz::worlddata::map::verified_assets>& models);
    [[nodiscard]] std::string window(khaoz::worlddata::map::square_place place) const;
    [[nodiscard]] plant_window_digests plant_window(khaoz::worlddata::map::square_place place) const;
    [[nodiscard]] digest_snapshot edit_digests() const;
    [[nodiscard]] std::map<std::string, khaoz::worlddata::map::short_digest, std::less<>>
    incoming(khaoz::worlddata::map::square_place square) const;
    [[nodiscard]] std::optional<khaoz::worlddata::map::short_digest>
    reach_digest(khaoz::worlddata::map::square_place square) const;

  private:
    using place = khaoz::worlddata::map::square_place;
    struct square_order {
        [[nodiscard]] bool operator()(place left, place right) const {
            return khaoz::worlddata::map::place_order(left, right) < 0;
        }
    };

    [[nodiscard]] const khaoz::worlddata::map::square_entry* entry(place square) const;
    [[nodiscard]] const khaoz::worlddata::map::reach_page* reach(place square) const;

    struct authored_row {
        place home;
        khaoz::worlddata::map::thing_kind kind;
        std::string_view quoted_id;
    };
    using rows = std::map<std::string, authored_row, std::less<>>;
    struct density_chunk {
        std::string layer;
        khaoz::worlddata::map::foliage::coord chunk;
        place home;
    };
    class seat_selection;
    void index_pieces(std::span<const khaoz::worlddata::map::written_file> files);
    void write_seats(khaoz::worlddata::map::form_writer& out, const khaoz::worlddata::map::scene_generation& captured,
                     place square, std::span<const place> loaded) const;

    khaoz::worlddata::map::start_page start_;
    std::unique_ptr<const khaoz::worlddata::map::folder_settings> settings_;
    std::optional<khaoz::worlddata::map::models_page> models_;
    std::map<place, khaoz::worlddata::map::region_page, square_order> regions_;
    std::map<place, khaoz::worlddata::map::reach_page, square_order> reaches_;
    rows objects_;
    rows patches_;
    std::map<std::string, place, std::less<>> mask_homes_;
    std::vector<density_chunk> chunks_;
    std::shared_ptr<const khaoz::worlddata::map::scene_generation> scene_;
};

} // namespace map_random
