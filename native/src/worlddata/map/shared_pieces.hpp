#pragma once

#include "folder_answers.hpp"
#include "held_piece.hpp"

#include <algorithm>
#include <cstdint>
#include <map>
#include <memory>
#include <mutex>
#include <optional>
#include <typeindex>
#include <utility>

namespace khaoz::worlddata::map {

/// What one file of a map says: the file with its length and hash, and the settings that its rows are read with. After
/// a save only the files that it has changed are others.
struct piece_key {
    folder_file name;
    std::optional<file_ref> file;
    digest256 settings;
    std::optional<file_ref> companion{};
};

struct store_counts {
    /// What at least one window holds now, each piece once.
    std::uint64_t pieces = 0;
    std::uint64_t bytes = 0;
    /// How often a good file was read, and how often in vain because another window had just read it too.
    std::uint64_t read = 0;
    std::uint64_t read_twice = 0;

    bool operator==(const store_counts&) const = default;
};

/// The table of the pieces that windows of any thread share. It keeps nothing alive: a piece goes when the last window
/// lets go of it, and may outlive the table. No lock is held while a file is read, so two windows that want the same
/// one at once both read it and keep the one that was there first.
class shared_pieces {
  public:
    /// The piece of this key, or what `read` makes of its file with a budget of its own. Throws what `read` throws, and
    /// budget_exceeded when the window could not have read it alone.
    template <typename Content, typename Read>
    [[nodiscard]] held_piece<Content> take(const piece_key& key, folder_budget& budget, const Read& read) const {
        const typed_key typed{key, std::type_index(typeid(Content))};
        auto found = table_->find(typed);
        if (!found.piece) {
            auto own = folder_budget::nested(budget);
            constexpr std::uint64_t room = sizeof(stored<Content>) + table_row_bytes;
            const budget_room owner_room(own, room);
            auto made = std::make_shared<stored<Content>>(read(own), typed, table_);
            const auto kept = made->content.retained_bytes() + room;
            found = table_->add({std::move(made), {kept, std::max(kept, own.peak())}});
        }
        return held_piece<Content>(content_of<Content>(std::move(found.piece)), found.cost, budget);
    }
    template <typename Content> [[nodiscard]] std::shared_ptr<const Content> find(const piece_key& key) const {
        return content_of<Content>(table_->find({key, std::type_index(typeid(Content))}).piece);
    }
    [[nodiscard]] store_counts counts() const noexcept { return table_->counts(); }

  private:
    struct typed_key {
        piece_key piece;
        std::type_index type;
    };
    struct key_less {
        bool operator()(const typed_key& a, const typed_key& b) const noexcept;
    };
    class table;

    /// A piece of any type, which takes its row out of the table when it dies.
    class stored_piece {
      public:
        stored_piece(const typed_key& key, std::shared_ptr<table> home) noexcept : key_(key), home_(std::move(home)) {}
        stored_piece(const stored_piece&) = delete;
        stored_piece& operator=(const stored_piece&) = delete;
        virtual ~stored_piece();

      private:
        friend class table;
        const typed_key key_;
        const std::shared_ptr<table> home_;
    };
    template <typename Content> class stored final : public stored_piece {
      public:
        stored(Content made, const typed_key& key, std::shared_ptr<table> home)
            : stored_piece(key, std::move(home)), content(std::move(made)) {}
        const Content content;
    };
    template <typename Content>
    static std::shared_ptr<const Content> content_of(std::shared_ptr<const stored_piece> piece) noexcept {
        if (!piece)
            return {};
        auto content = std::static_pointer_cast<const stored<Content>>(std::move(piece));
        const auto* inside = &content->content;
        return {std::move(content), inside};
    }

    struct priced_piece {
        std::shared_ptr<const stored_piece> piece;
        share_cost cost;
    };

    class table {
      public:
        [[nodiscard]] priced_piece find(const typed_key& key) const;
        /// Puts a piece in, or gives the one that another window has put there meanwhile.
        [[nodiscard]] priced_piece add(priced_piece made);
        void remove(const stored_piece& piece) noexcept;
        [[nodiscard]] store_counts counts() const noexcept;

      private:
        struct row {
            std::weak_ptr<const stored_piece> piece;
            /// A new piece can stand here before the old one of the same key has taken itself out.
            const stored_piece* address = nullptr;
            share_cost cost;
        };

        mutable std::mutex mutex_;
        std::map<typed_key, row, key_less> rows_;
        store_counts counts_;
    };
    /// More than the row of a piece and the two counters of its owners take.
    static constexpr std::uint64_t table_row_bytes = 320;

    std::shared_ptr<table> table_ = std::make_shared<table>();
};

} // namespace khaoz::worlddata::map
