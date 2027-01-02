#pragma once

#include "map_every_record.hpp"
#include "map_folder_rows.hpp"
#include "map_wide_ground.hpp"

#include "worlddata/map/floor_places.hpp"
#include "worlddata/map/leased_ground.hpp"
#include "worlddata/map/refusal_error.hpp"
#include "worlddata/map/scene_generation.hpp"
#include "worlddata/map/surface_incidence.hpp"

#include <array>
#include <charconv>
#include <cmath>
#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map::test_folder {

/// A line between two lattice points of its floor.
struct ground_line {
    std::string id;
    std::pair<std::int32_t, std::int32_t> from;
    std::pair<std::int32_t, std::int32_t> to;
};

/// One strip of level ground in the slot of a floor, with lines through it. Unless it says otherwise, the cells lie 28
/// to 36 m south of the north side of the slot.
struct ground_strip {
    std::string_view floor;
    std::int32_t slot_x;
    /// The name of a line, and the cell to the east of whose corner it begins. It is one metre long.
    std::vector<std::pair<std::string, std::int32_t>> lines{};
    std::vector<ground_line> free_lines{};
    std::int32_t slot_z = -1;
    level_cells cells{28, 8};
    /// Whole rows of other records.
    std::vector<std::string> records{};
    /// Whole rows of the transforms of its records, in the order of their names over all strips.
    std::vector<std::string> transforms{};
};

/// The shortest text that reads back equal, as both formats write a number.
inline std::string json_number(double value) {
    std::array<char, 64> text{};
    const auto end = std::to_chars(text.data(), text.data() + text.size(), value, std::chars_format::fixed).ptr;
    return {text.data(), end};
}

inline std::string transform_row(std::string_view kind, std::string_view id, const effective_transform& pose) {
    return R"({"kind":")" + std::string(kind) + R"(","ownerId":")" + std::string(id) + R"(","transform":{"x":)" +
           json_number(pose.x) + R"(,"y":0,"z":)" + json_number(pose.z) + R"(,"yawRadians":)" +
           json_number(pose.yaw_radians) + R"(,"scale":)" + json_number(pose.scale) + R"(},"sourceDigest":")" +
           std::string(64, '0') + "\"}";
}

/// How many cells of a floor lie on a metre of its lattice.
struct cells_in_a_metre {
    std::int32_t floor = 1;
    std::int32_t moved = 1;
};

/// Writes a made-up map in both formats. Its floor "floor" stands in map.json, and "moved" has the transform. A storey
/// stands in square 0, 0, so the first ring that names it has to stand there too.
class moved_ground {
  public:
    moved_ground(const effective_transform& pose, const std::vector<ground_strip>& strips, cells_in_a_metre cells = {},
                 std::string_view storey = {}) {
        constexpr std::string_view metre_cells = R"("cellUnitMetres":{"numerator":1,"denominator":1})";
        const auto with_cells = [&](const std::string& floor, std::int32_t parts) {
            return changed(floor, {metre_cells,
                                   R"("cellUnitMetres":{"numerator":1,"denominator":)" + std::to_string(parts) + "}"});
        };
        auto settings = canonical_line(copy_.read("map.json"));
        const std::string plain(canonical_items(value_of(settings, "surfaces")).front());
        const auto floor = with_cells(plain, cells.floor);
        settings = changed(settings, {plain, floor});
        const auto storey_row =
            R"({"payloadVersion":1,"id":")" + std::string(storey) + R"(","name":"Ground floor","instanceId":null})";
        if (!storey.empty())
            settings.insert(settings.size() - 1, R"(,"buildingIntent":{"payloadVersion":1})");
        const auto moved = with_cells(changed(plain, {R"("id":"floor")", R"("id":"moved")"}), cells.moved);
        const auto square = [](std::int64_t x, std::int64_t z) {
            return std::to_string(x) + "\t" + std::to_string(z) + "\t";
        };
        const auto home =
            square(std::llround(std::floor(pose.x / square_metres)), std::llround(std::floor(pose.z / square_metres)));
        // The rows of a floor run to the south, so its slots count the other way round.
        const auto stands = [&](const ground_strip& strip) {
            return strip.floor == "moved"
                       ? home
                       : square(std::llround(std::floor(static_cast<double>(strip.slot_x) / cells.floor)),
                                std::llround(std::floor(static_cast<double>(-1 - strip.slot_z) / cells.floor)));
        };
        std::vector<std::string> lines{"settings\t" + settings, "thing\t" + home + "surface\t" + moved};
        std::string transforms;
        for (const auto& strip : strips)
            for (const auto& row : strip.transforms) {
                lines.push_back("thing\t" + stands(strip) + "transform\t" + row);
                transforms.append(row).append(",");
            }
        const auto of_floor = transform_row("Surface", "moved", pose);
        lines.push_back("thing\t" + home + "transform\t" + of_floor);
        transforms.append(of_floor);
        if (!storey.empty())
            lines.push_back("thing\t" + square(0, 0) + "storey\t" + storey_row);
        std::string patches("[");
        lines.reserve(lines.size() + strips.size());
        for (const auto& strip : strips) {
            const auto key = patch_key(strip.floor, strip.slot_x, strip.slot_z);
            auto records = strip.records;
            records.reserve(records.size() + strip.lines.size() + strip.free_lines.size());
            for (const auto& [id, x] : strip.lines)
                records.push_back(chain(id, key, {{x, -32}, {x + 1, -32}}));
            for (const auto& [id, from, to] : strip.free_lines)
                records.push_back(chain(id, key, {from, to}));
            std::ranges::sort(records, ordinal_less{}, [](const std::string& record) {
                const auto id = value_of(record, "id");
                return id.substr(0, id.size() - 1);
            });
            const auto row = patch_text(key, strip.cells, records);
            patches.append(patches.size() == 1 ? "" : ",").append(row);
            lines.push_back("patch\t" + stands(strip) + row);
        }
        const std::vector<std::string_view> rows(lines.begin(), lines.end());
        write_rows(copy_, rows);
        folder_budget budget;
        const loose_pieces pieces(copy_.path(""));
        const auto pages = write_pages(pieces.pieces(), models_of("river"), budget);
        if (const auto* failure = std::get_if<folder_failure>(&pages))
            FAIL(describe(*failure));
        for (const auto& page : std::get<std::vector<written_file>>(pages))
            copy_.write({folder_path(page.name).value_or(""), page.text});

        auto whole = canonical_line(read_bytes("fixtures/map/maps/river/whole.json"));
        whole = changed(whole, {value_of(whole, "surfacePatches"), patches.append("]")});
        whole = changed(whole, {value_of(value_of(whole, "water"), "bodies"), "[]"});
        const std::string old(canonical_items(value_of(whole, "surfaces")).front());
        const auto unsigned_floor = changed(old, {value_of(old, "semanticSha256"), "\"\""});
        const auto first = with_cells(unsigned_floor, cells.floor);
        const auto second = with_cells(changed(unsigned_floor, {R"("id":"floor")", R"("id":"moved")"}), cells.moved);
        whole = changed(whole, {value_of(whole, "surfaces"), "[" + first + "," + second + "]"});
        whole = changed(
            whole, {R"("supportRecipe":)", R"("nativeResourceTransforms":[)" + transforms + R"(],"supportRecipe":)"});
        if (!storey.empty())
            whole = changed(
                whole,
                {R"("supportRecipe":)",
                 R"("buildingIntent":{"payloadVersion":1,"roofLinks":[],"roofGroups":[],"lights":[],"markers":[],"storeys":[)" +
                     storey_row + R"(]},"supportRecipe":)"});
        copy_.write({"whole.json", whole});
    }

    [[nodiscard]] std::string nine() const { return copy_.place() + "/whole.json"; }
    [[nodiscard]] std::string ten() const { return copy_.place(); }
    /// Changes the ground of a square in both formats, as another program would that checks nothing.
    template <typename Edit> void damage(square_place square, const Edit& edit) const {
        const auto ground = folder_path({folder_kind::ground, square}).value_or("");
        copy_.save(ground, edit(copy_.read(ground)));
        copy_.write({"whole.json", edit(copy_.read("whole.json"))});
    }

  private:
    map_copy copy_{"river"};
};

/// Hands every question on to another search.
class passing_session : public acquisition_source {
  public:
    explicit passing_session(std::unique_ptr<acquisition_source> inner) : inner_(std::move(inner)) {}

    std::string_view snapshot_id() const noexcept override { return inner_->snapshot_id(); }
    std::string_view root_sha256() const noexcept override { return inner_->root_sha256(); }
    acquisition_observation<acquisition_discovery> find() noexcept override { return inner_->find(); }
    acquisition_observation<patch_answer> read(patch_key_view key) noexcept override { return inner_->read(key); }
    lattice_result<std::optional<effective_surface>> surface(std::string_view id) noexcept override {
        return inner_->surface(id);
    }
    lattice_result<std::optional<std::span<const surface_incident_record>>>
    incidents(patch_key_view key) noexcept override {
        return inner_->incidents(key);
    }
    lattice_result<std::span<const surface_incident_record>> over(const membership_rect& window) noexcept override {
        return inner_->over(window);
    }
    lattice_result<std::span<const record_ref>> stored_over(const membership_rect& window) noexcept override {
        return inner_->stored_over(window);
    }
    lattice_result<bool> meets(const surface_patch& patch) noexcept override { return inner_->meets(patch); }
    const acquisition_reservations& reserved() const noexcept override { return inner_->reserved(); }
    std::int32_t pages_read() const noexcept override { return inner_->pages_read(); }
    bool vouches_for_patch_digests() const noexcept override { return inner_->vouches_for_patch_digests(); }

  private:
    std::unique_ptr<acquisition_source> inner_;
};

/// The ground of format 9 with lists that know where each floor really stands, and with the records over a window, as a
/// map folder answers them.
class corrected_ground final : public stored_ground {
  public:
    explicit corrected_ground(const scene_generation& nine)
        : ground_(nine.ground()), places_(places_of(*nine.root())),
          records_(nine.root()->patches(), floors_of(nine.lease().picture().surfaces)), every_(nine) {
        const auto patches = records_.patches();
        for (const auto& list : incident_rows(records_, {}, places_)) {
            auto& named = lists_.emplace_back();
            named.reserve(list.size());
            for (const auto at : list) {
                const auto& row = records_.rows()[at];
                const auto anchor = patches[row.patch]->data().key;
                named.push_back(
                    {std::string(row.record->id), {std::string(anchor.surface_id), anchor.slot_x, anchor.slot_z}});
            }
        }
    }

    [[nodiscard]] std::string_view snapshot_id() const noexcept override { return ground_->snapshot_id(); }
    [[nodiscard]] std::string_view root_sha256() const noexcept override { return ground_->root_sha256(); }
    [[nodiscard]] std::string_view folder() const noexcept override { return ground_->folder(); }
    [[nodiscard]] const map_surface* surface(std::string_view id) const override { return ground_->surface(id); }
    [[nodiscard]] lattice_result<std::vector<record_ref>> over(const membership_rect& window) const noexcept override {
        try {
            return every_.over(window);
        } catch (const refusal_error& error) {
            return error.detail;
        } catch (...) {
            return refusal(refusal_reason::out_of_memory);
        }
    }
    [[nodiscard]] ground_session open(const space_scope& scope, const ground_options& options) const noexcept override {
        auto inner = ground_->open(scope, options);
        if (auto* session = std::get_if<std::unique_ptr<acquisition_source>>(&inner))
            return std::make_unique<corrected_session>(
                *this, std::move(*session), scope,
                options.floors.empty() ? 0U : places_.of(options.floors.front()->ground.id));
        return inner;
    }

  private:
    class corrected_session final : public passing_session {
      public:
        corrected_session(const corrected_ground& ground, std::unique_ptr<acquisition_source> inner,
                          const space_scope& scope, std::uint32_t place)
            : passing_session(std::move(inner)), ground_(ground), scope_(scope), place_(place) {}

        lattice_result<bool> meets(const surface_patch& patch) noexcept override {
            return window_meets(scope_, place_, patch, ground_.records_.frame(patch.data().key.surface_id),
                                ground_.places_);
        }
        lattice_result<std::optional<std::span<const surface_incident_record>>>
        incidents(patch_key_view key) noexcept override {
            const auto patches = ground_.records_.patches();
            // A map in tiles has its patches in files, and none of these floors has moved.
            if (patches.empty())
                return passing_session::incidents(key);
            for (std::size_t at = 0; at < patches.size(); ++at)
                if (key_compare(patches[at]->data().key, key) == 0)
                    return std::optional(std::span<const surface_incident_record>(ground_.lists_[at]));
            return std::optional(std::span<const surface_incident_record>());
        }

      private:
        const corrected_ground& ground_;
        space_scope scope_;
        std::uint32_t place_;
    };

    static floor_places places_of(const map_root& root) {
        std::vector<floor_places::moved_floor> moved;
        if (const auto* block = root.resource_transforms())
            for (const auto& row : block->rows())
                if (row.kind == "Surface")
                    moved.push_back({row.owner_id, row.pose});
        return floor_places(std::move(moved));
    }
    static std::vector<ground_surface> floors_of(std::span<const map_surface> surfaces) {
        std::vector<ground_surface> floors;
        for (const auto& surface : surfaces)
            floors.push_back(surface.ground);
        std::ranges::sort(floors, ordinal_less{}, &ground_surface::id);
        return floors;
    }

    std::shared_ptr<const stored_ground> ground_;
    floor_places places_;
    resident_records records_;
    /// What touches each patch, in the order of the patches.
    std::vector<std::vector<surface_incident_record>> lists_;
    every_record every_;
};

/// Format 9 with another ground.
class scene_on_ground : public scene_source {
  public:
    scene_on_ground(std::shared_ptr<const scene_source> scene, std::shared_ptr<const stored_ground> ground)
        : scene_(std::move(scene)), ground_(std::move(ground)) {}

    const std::shared_ptr<const map_root>& root() const noexcept override { return scene_->root(); }
    const std::shared_ptr<const stored_ground>& ground() const noexcept override { return ground_; }
    void compare_manifest(const open_map* map) const override { scene_->compare_manifest(map); }
    const verified_assets& assets() const noexcept override { return scene_->assets(); }
    std::shared_ptr<const verified_assets> assets_owner() const noexcept override { return scene_->assets_owner(); }
    std::string_view digest() const noexcept override { return scene_->digest(); }
    std::string_view root_digest() const noexcept override { return scene_->root_digest(); }
    const scene_refused* ended() const noexcept override { return scene_->ended(); }
    std::optional<scene_whole_counts> whole_counts() const noexcept override { return scene_->whole_counts(); }
    const scene_resource* row(scene_dependency_key key) const override { return scene_->row(key); }
    const scene_owner* owner(std::string_view id) const override { return scene_->owner(id); }
    std::optional<scene_patch> patch(std::string_view id) const override { return scene_->patch(id); }
    std::vector<patch_key_view> patches_of(std::string_view surface) const override {
        return scene_->patches_of(surface);
    }
    std::vector<patch_key_view> patches_in(std::string_view surface,
                                           std::span<const surface_slot_rect> slots) const override {
        return scene_->patches_in(surface, slots);
    }
    const map_surface* surface(std::string_view id) const override { return scene_->surface(id); }
    std::optional<patch_key_view> record(std::string_view id) const override { return scene_->record(id); }
    const standalone_transform* pose(scene_dependency_key key) const override { return scene_->pose(key); }
    std::optional<std::span<const prefab_storey>> storeys() const noexcept override { return scene_->storeys(); }
    const prefab_storey* storey(std::string_view id) const override { return scene_->storey(id); }
    bool is_global(scene_dependency_key key) const override { return scene_->is_global(key); }
    std::vector<scene_dependency_key> touching(scene_box box, scene_channels channels, scene_row_filter filter,
                                               std::size_t maximum, std::uint64_t& visits) const override {
        return scene_->touching(box, channels, filter, maximum, visits);
    }
    std::vector<scene_dependency_key> found_by(const scene_ground_search& window, std::size_t maximum,
                                               std::uint64_t& visits) const override {
        return scene_->found_by(window, maximum, visits);
    }
    std::vector<scene_painter> painters_near(const membership_rect& window) const override {
        return scene_->painters_near(window);
    }
    std::span<const prefab_reference* const> roofs_of(scene_dependency_key key) const override {
        return scene_->roofs_of(key);
    }
    const scene_roofs& map_roofs() const override { return scene_->map_roofs(); }
    const scene_plants& foliage_metadata() const override { return scene_->foliage_metadata(); }
    std::optional<scene_chunk> chunk(std::string_view id) const override { return scene_->chunk(id); }
    const foliage::density_source* foliage_source() const noexcept override { return scene_->foliage_source(); }

  private:
    std::shared_ptr<const scene_source> scene_;
    std::shared_ptr<const stored_ground> ground_;
};

} // namespace khaoz::worlddata::map::test_folder
