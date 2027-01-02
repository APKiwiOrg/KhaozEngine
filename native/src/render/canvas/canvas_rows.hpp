#pragma once

#include "canvas_plan.hpp"
#include "gpu/texture_hold.hpp"

#include <algorithm>
#include <limits>
#include <memory>
#include <thread>
#include <vector>

namespace khaoz::render::canvas {

// One array of a list. The caller sees where it lies and how much fits. Only the count is ever read back.
template <class Entry> class shown_array {
  public:
    shown_array(Entry*& shown_entries, const uint32_t& written_count, uint32_t& shown_room) noexcept
        : shown_entries_(shown_entries), count_(written_count), shown_room_(shown_room) {}

    [[nodiscard]] std::span<Entry> written(uint32_t limit = std::numeric_limits<uint32_t>::max()) const {
        const uint32_t count = count_;
        if (count > room_ || count > limit)
            throw input_failure{KHAOZ_CANVAS_REASON_COUNT};
        return {entries_.get(), count};
    }

    [[nodiscard]] uint32_t room() const noexcept { return room_; }
    [[nodiscard]] Entry& operator[](size_t index) const noexcept { return entries_[index]; }

    void reserve(uint32_t wanted) {
        const auto kept = written();
        if (wanted <= room_)
            return;
        constexpr uint64_t smallest = 64;
        const auto entries = static_cast<uint32_t>(std::min<uint64_t>(
            std::max({smallest, uint64_t{wanted}, uint64_t{room_} * 2}), std::numeric_limits<uint32_t>::max()));
        auto larger = std::make_unique_for_overwrite<Entry[]>(entries);
        std::ranges::copy(kept, larger.get());
        entries_ = std::move(larger);
        shown_entries_ = entries_.get();
        shown_room_ = room_ = entries;
    }

  private:
    std::unique_ptr<Entry[]> entries_;
    uint32_t room_{};
    Entry*& shown_entries_;
    const uint32_t& count_;
    uint32_t& shown_room_;
};

class row_list {
  public:
    row_list();
    row_list(const row_list&) = delete;
    row_list& operator=(const row_list&) = delete;

    [[nodiscard]] khaoz_canvas_list* arrays() noexcept { return &shown_; }
    void reserve(const khaoz_canvas_list_room& room);
    [[nodiscard]] uint32_t picture(const khaoz_canvas_picture& wanted);
    // What the caller has written so far. It stays valid until the list changes.
    [[nodiscard]] display_list read();
    void clear() noexcept;
    [[nodiscard]] bool owned_by_caller() const noexcept { return owner_ == std::this_thread::get_id(); }
    void abandon() noexcept;

  private:
    [[nodiscard]] uint32_t& number_of(const khaoz_canvas_picture& wanted) noexcept;

    std::thread::id owner_{std::this_thread::get_id()};
    khaoz_canvas_list shown_{};
    shown_array<khaoz_canvas_row> rows_{shown_.rows, shown_.row_count, shown_.row_room};
    shown_array<khaoz_canvas_fill> fills_{shown_.fills, shown_.fill_count, shown_.fill_room};
    shown_array<khaoz_canvas_text> texts_{shown_.texts, shown_.text_count, shown_.text_room};
    shown_array<uint16_t> units_{shown_.units, shown_.unit_count, shown_.unit_room};
    shown_array<khaoz_canvas_picture> pictures_{shown_.pictures, shown_.picture_count, shown_.picture_room};
    std::vector<gpu::texture_hold> held_;
    std::vector<uint32_t> numbers_;
};

} // namespace khaoz::render::canvas
