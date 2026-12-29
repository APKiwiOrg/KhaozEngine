#pragma once

#include "version.hpp"

#include <concepts>
#include <limits>
#include <map>
#include <mutex>
#include <stdexcept>
#include <typeinfo>

namespace khaoz::worlddata {

class document {
  public:
    document();

    template <std::derived_from<block> T> T& draft(block_key key, change_cause cause) {
        const auto pending = drafts_.find(key);
        const block* source = pending == drafts_.end() ? newest()->find(key) : pending->second.value.get();
        if (source && typeid(*source) != typeid(T))
            throw std::invalid_argument("World data block type does not match its key");
        if (pending != drafts_.end() && source) {
            pending->second.cause = combined_cause(pending->second.cause, cause);
            return static_cast<T&>(*pending->second.value);
        }

        draft_owner value(source ? new T(static_cast<const T&>(*source)) : new T());
        auto& result = static_cast<T&>(*value);
        set_draft(key, std::move(value), cause);
        return result;
    }

    void remove(block_key key, change_cause cause);
    void set_draft_candidates(block_key key, uint32_t candidates) { drafts_.at(key).candidates = candidates; }
    [[nodiscard]] bool has_drafts() const noexcept { return !drafts_.empty(); }
    /// Drops the drafts and nothing else. A prepared version stays.
    void discard_drafts() noexcept { drafts_.clear(); }

    /// The generation that the next prepared version gets.
    uint64_t next_generation() const;
    /// Makes a version of the drafts that lease_current does not give out. The next drafts start from it.
    version_lease prepare();
    /// Shows this prepared version to everybody. False without effect unless it is the newest one and no draft waits.
    [[nodiscard]] bool publish(const version& prepared);
    /// Prepares and shows a version only when no hidden version waits.
    version_lease publish();
    /// Forgets the drafts and every version that was prepared since the last publish.
    void abandon() noexcept;

    version_lease lease_current() const;
    /// Gives the version the next draft starts from. Only the writer calls this.
    version_lease lease_newest() const;
    [[nodiscard]] bool hidden_version_waits() const noexcept { return prepared_ != nullptr; }

  private:
    struct release_block {
        void operator()(block* value) const noexcept { value->release(); }
    };
    using draft_owner = std::unique_ptr<block, release_block>;
    struct draft_entry {
        draft_owner value;
        change_cause cause;
        uint32_t candidates = std::numeric_limits<uint32_t>::max();
    };

    static change_cause combined_cause(change_cause first, change_cause second) noexcept;
    void set_draft(block_key key, draft_owner value, change_cause cause);
    const std::shared_ptr<const version>& newest() const noexcept { return prepared_ ? prepared_ : current_; }
    void show_prepared();

    // Guards current_ against lease_current. Only the writer touches the other members.
    mutable std::mutex head_mutex_;
    std::shared_ptr<const version> current_;
    // The newest prepared version while it is not shown.
    std::shared_ptr<const version> prepared_;
    std::map<block_key, draft_entry> drafts_;
    // The highest generation that a version ever got. An abandoned number stays taken.
    uint64_t last_generation_ = 0;
};

} // namespace khaoz::worlddata
