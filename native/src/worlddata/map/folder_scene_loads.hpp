#pragma once

#include "folder_library.hpp"
#include "folder_plant_rows.hpp"
#include "folder_read_files.hpp"
#include "folder_scene_owners.hpp"
#include "folder_standing_records.hpp"
#include "refusal_error.hpp"
#include "scene_capture_checks.hpp"

#include <cstdint>
#include <memory>
#include <new>
#include <optional>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {

/// What a window had to read beside its first batch.
struct folder_load_counts {
    std::uint64_t windows = 0;
    /// How often a question had to wait for something that was not read yet.
    std::uint64_t rounds = 0;
    /// The squares, reach pages and names that were read in these rounds.
    std::uint64_t single = 0;
    /// The names among them, for which no row has led to a square.
    std::uint64_t names = 0;
    /// The plant files.
    std::uint64_t plants = 0;
};

/// An opened map folder with everything that one window reads of it, and the one place that reads. One thread uses it
/// at a time, and it lives as long as the last product that points into it.
class folder_scene_loads {
  public:
    /// Throws folder_refused.
    folder_scene_loads(std::string_view directory, std::shared_ptr<const verified_assets> assets, std::uint64_t limit);
    folder_scene_loads(std::shared_ptr<const folder_library> library, std::uint64_t limit);
    folder_scene_loads(const folder_scene_loads&) = delete;
    folder_scene_loads& operator=(const folder_scene_loads&) = delete;

    /// Asks the rows of the ground, or whatever the question knows itself, until nothing is missing any more. Throws
    /// scene_refused when something cannot be read.
    template <typename Ask> auto settled(const Ask& ask) {
        return guarded([&] {
            for (;;) {
                auto answer = ask(rows_);
                const auto* missing = std::get_if<not_loaded>(&answer);
                if (missing == nullptr)
                    return std::get<0>(std::move(answer));
                load(*missing);
            }
        });
    }
    /// Reads the squares that a window touches in one go, when it asks for the first time.
    void prepare_once(const scene_box& box);
    /// Finishes this revision and retains the requested reach rows. Every later load is refused.
    void end() noexcept;

    [[nodiscard]] const map_folder& map() const noexcept { return map_; }
    [[nodiscard]] const std::shared_ptr<const map_root>& root() const noexcept { return opened_->root(); }
    [[nodiscard]] const std::shared_ptr<const verified_assets>& assets() const noexcept { return opened_->models(); }
    [[nodiscard]] folder_scene_rows& rows() noexcept { return rows_; }
    [[nodiscard]] folder_standing_records& records() noexcept { return records_; }
    [[nodiscard]] folder_scene_owners& owners() noexcept { return owners_; }
    [[nodiscard]] folder_plant_chunks& chunks() noexcept { return chunks_; }
    [[nodiscard]] folder_plant_rows& plants() noexcept { return plants_; }
    [[nodiscard]] const folder_reading& reading() const noexcept { return reading_; }
    /// The files out of which everything here comes.
    [[nodiscard]] read_files files() const { return files_of(map_, squares_, rows_.names()); }
    [[nodiscard]] const folder_load_counts& counts() const noexcept { return counts_; }
    [[nodiscard]] std::uint64_t held_bytes() const noexcept { return budget_.used(); }
    /// For what a reader of this window builds beside it. It lives shorter than this.
    [[nodiscard]] folder_budget& budget() noexcept { return budget_; }
    /// Ends the window because its budget has no room left.
    [[nodiscard]] refusal no_room();
    /// How reading ended for this window, or null as long as nothing went wrong.
    [[nodiscard]] const scene_refused* ended() const noexcept { return end_ ? &*end_ : nullptr; }
    /// The digest of everything that the map says, in the place of the digest of the root.
    [[nodiscard]] std::string_view world_digest() const noexcept { return opened_->world_digest(); }

  private:
    /// Runs work and turns what it throws into the one way in which a window ends. An ended window gives nothing any
    /// more, because what it was about to keep can be there in part.
    template <typename Work> auto guarded(const Work& work) {
        if (end_)
            throw scene_refused(*end_);
        try {
            return work();
        } catch (const folder_refused& failure) {
            throw end_load(failure.detail);
        } catch (const budget_exceeded&) {
            throw end_load({folder_fault::over_budget, {folder_kind::world}});
        } catch (const refusal_error& failure) {
            if (failure.detail.reason != refusal_reason::out_of_memory)
                throw;
            throw end_load({folder_fault::out_of_memory, {folder_kind::world}});
        } catch (const std::bad_alloc&) {
            throw end_load({folder_fault::out_of_memory, {folder_kind::world}});
        } catch (const std::length_error&) {
            throw end_load({folder_fault::out_of_memory, {folder_kind::world}});
        }
    }
    [[nodiscard]] static scene_refused window_end(const folder_failure& failure);
    [[nodiscard]] std::optional<folder_failure> recheck_revision() const noexcept;
    [[nodiscard]] scene_refused end_load(const folder_failure& failure);
    /// Remembers the first end of the window.
    [[nodiscard]] scene_refused end_with(scene_refused reason);
    /// Every load of a window goes through here.
    void load(const not_loaded& missing);
    void before_load();

    folder_budget budget_;
    std::shared_ptr<const folder_library> library_;
    held_piece<opened_folder> opened_;
    const map_folder& map_;
    std::optional<budget_room> revision_room_;
    folder_squares squares_;
    folder_reading reading_;
    folder_scene_rows rows_;
    folder_standing_records records_;
    folder_plant_chunks chunks_;
    folder_scene_owners owners_;
    folder_plant_rows plants_;
    folder_load_counts counts_;
    std::optional<scene_refused> end_;
    bool ended_ = false;
};

} // namespace khaoz::worlddata::map
