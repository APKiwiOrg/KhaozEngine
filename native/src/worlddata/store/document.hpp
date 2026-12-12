#pragma once

#include "version.hpp"

#include <concepts>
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
        const block* source = pending == drafts_.end() ? current_->find(key) : pending->second.value.get();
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
    void discard_drafts() noexcept { drafts_.clear(); }
    version_lease publish();
    version_lease lease_current() const;

  private:
    struct release_block {
        void operator()(block* value) const noexcept { value->release(); }
    };
    using draft_owner = std::unique_ptr<block, release_block>;
    struct draft_entry {
        draft_owner value;
        change_cause cause;
    };

    static change_cause combined_cause(change_cause first, change_cause second) noexcept;
    void set_draft(block_key key, draft_owner value, change_cause cause);

    mutable std::mutex head_mutex_;
    std::shared_ptr<const version> current_;
    std::map<block_key, draft_entry> drafts_;
};

} // namespace khaoz::worlddata
