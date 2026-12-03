#pragma once

#include "khaoz/khaoz_world.h"

#include <algorithm>
#include <cstddef>
#include <span>
#include <vector>

namespace khaoz::physics {

enum class HandleKind : uint8_t { world = 1, shape = 2, body = 3, constraint = 4 };

struct Token {
    static constexpr uint32_t slot_count = 1u << 20u;
    static constexpr uint32_t max_identity = (1u << 24u) - 1;

    static khaoz_token make(uint32_t identity, HandleKind kind, uint16_t generation, uint32_t slot) noexcept {
        return (uint64_t(identity) << 40u) | (uint64_t(kind) << 36u) | (uint64_t(generation) << 20u) | slot;
    }

    static uint32_t identity(khaoz_token token) noexcept { return uint32_t(token >> 40u); }
    static uint32_t slot(khaoz_token token) noexcept { return uint32_t(token) & (slot_count - 1u); }
    static uint16_t generation(khaoz_token token) noexcept { return uint16_t(token >> 20u); }

    static khaoz_status check(khaoz_token token, HandleKind kind, uint32_t world) noexcept {
        if (token == 0)
            return KHAOZ_ERROR_STALE_HANDLE;
        if (((token >> 36u) & 0xfu) != uint64_t(kind))
            return KHAOZ_ERROR_WRONG_KIND;
        if (identity(token) != world)
            return KHAOZ_ERROR_WRONG_OWNER;
        return KHAOZ_OK;
    }
};

template <class T, HandleKind Kind> class HandleTable {
    struct Slot {
        T value{};
        uint32_t next_free = Token::slot_count;
        uint16_t generation = 1;
        bool live = false;
    };

  public:
    explicit HandleTable(uint32_t world) noexcept : world_(world) {}

    khaoz_status find(khaoz_token token, const T*& value) const noexcept {
        if (const auto status = Token::check(token, Kind, world_); status != KHAOZ_OK)
            return status;
        const auto index = Token::slot(token);
        if (index >= slots_.size() || !slots_[index].live || slots_[index].generation != Token::generation(token))
            return KHAOZ_ERROR_STALE_HANDLE;
        value = &slots_[index].value;
        return KHAOZ_OK;
    }

    class Reservation {
      public:
        explicit Reservation(const HandleTable& table)
            : table_(table), next_new_(uint32_t(table.slots_.size())), next_free_(table.free_) {}

        khaoz_token take() {
            if (!released_.empty()) {
                const auto token = released_.back();
                released_.pop_back();
                return token;
            }
            if (next_free_ != Token::slot_count) {
                const auto index = next_free_;
                const auto& slot = table_.slots_[index];
                next_free_ = slot.next_free;
                return Token::make(table_.world_, Kind, slot.generation, index);
            }
            if (next_new_ == Token::slot_count)
                return 0;
            return Token::make(table_.world_, Kind, 1, next_new_++);
        }

        void release(khaoz_token token) {
            if (const auto generation = Token::generation(token); generation != UINT16_MAX)
                released_.push_back(Token::make(table_.world_, Kind, uint16_t(generation + 1), Token::slot(token)));
        }

        size_t new_slots() const { return next_new_ - table_.slots_.size(); }

      private:
        const HandleTable& table_;
        uint32_t next_new_;
        uint32_t next_free_;
        std::vector<khaoz_token> released_;
    };

    void reserve_new_slots(size_t adds) {
        const auto required = slots_.size() + std::min(adds, size_t(Token::slot_count) - slots_.size());
        if (required > slots_.capacity())
            slots_.reserve(std::min(size_t(Token::slot_count), std::max(required, slots_.capacity() * 2)));
    }

    khaoz_token insert(const T& value) {
        uint32_t index = free_;
        if (index == Token::slot_count) {
            index = uint32_t(slots_.size());
            slots_.emplace_back();
        } else {
            free_ = slots_[index].next_free;
        }
        auto& slot = slots_[index];
        slot.value = value;
        slot.live = true;
        return Token::make(world_, Kind, slot.generation, index);
    }

    template <class Action> void for_each(Action action) const {
        for (const auto& slot : slots_)
            if (slot.live)
                action(slot.value);
    }

    struct SlotLayout {
        uint32_t next_free;
        uint16_t generation;
        uint8_t live;
    };

    std::vector<SlotLayout> checkpoint_layout() const {
        std::vector<SlotLayout> layout;
        layout.reserve(slots_.size());
        for (const auto& slot : slots_)
            layout.push_back({slot.next_free, slot.generation, uint8_t(slot.live)});
        return layout;
    }

    uint32_t first_free_slot() const { return free_; }

    bool restore_layout(std::span<const SlotLayout> layout, uint32_t free) {
        std::vector<bool> visited(layout.size(), false);
        for (auto index = free; index != Token::slot_count; index = layout[index].next_free) {
            if (index >= layout.size() || visited[index] || layout[index].live)
                return false;
            visited[index] = true;
        }
        for (size_t index = 0; index < layout.size(); ++index) {
            const auto& row = layout[index];
            const bool available = !row.live && row.generation != UINT16_MAX;
            if (row.live > 1 || row.generation == 0 || (available && !visited[index]) || (row.live && visited[index]))
                return false;
            slots_.push_back({{}, row.next_free, row.generation, row.live != 0});
        }
        free_ = free;
        return true;
    }

    T* restore_slot(khaoz_token token) {
        const T* existing;
        return find(token, existing) == KHAOZ_OK ? &slots_[Token::slot(token)].value : nullptr;
    }

    size_t live_slots() const {
        return size_t(std::count_if(slots_.begin(), slots_.end(), [](const Slot& slot) { return slot.live; }));
    }

    void erase(khaoz_token token) noexcept {
        const auto index = Token::slot(token);
        auto& slot = slots_[index];
        slot.live = false;
        slot.value = {};
        if (slot.generation != UINT16_MAX) {
            ++slot.generation;
            slot.next_free = free_;
            free_ = index;
        }
    }

  private:
    uint32_t world_;
    uint32_t free_ = Token::slot_count;
    std::vector<Slot> slots_;
};

} // namespace khaoz::physics
