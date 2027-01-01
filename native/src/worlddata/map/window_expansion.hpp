#pragma once

#include "acquisition_facts.hpp"

#include <functional>

namespace khaoz::worlddata::map {

struct acquisition_request;

/// What the expansion of a window asks of its acquisition.
class window_reader {
  public:
    window_reader() = default;
    window_reader(const window_reader&) = delete;
    window_reader& operator=(const window_reader&) = delete;
    virtual ~window_reader() = default;

    virtual const effective_surface& surface(std::string_view id) = 0;
    virtual void read(patch_key_view key, bool record_anchor) = 0;
    /// The records that touch a read patch, until the next question. None when the source does not know them.
    virtual std::span<const surface_incident_record> incidents(patch_key_view key) = 0;
    /// True when the window lies over the patch, whatever its filters say.
    virtual bool meets(const surface_patch& patch) = 0;
    /// The slots that the footprints of the window need as floors and ceilings and that nobody has asked for.
    virtual std::vector<patch_key_view> bounds() = 0;
    virtual void check_depth(std::int64_t depth) = 0;
    virtual void reserve(std::uint64_t bytes) = 0;
};

/// Chooses the records of a window. A patch that the window meets brings all its records and asks what touches it.
/// Any other patch is read for a record, for heights or for a bound, and brings only what the window needs of it.
class window_expansion {
  public:
    window_expansion(acquisition_facts& facts, const acquisition_request& request, const acquisition_window& window,
                     window_reader& reader);

    /// Takes in a patch that the search has found, or an empty slot that it has covered.
    void found(patch_key_view key) { whole(key, 0); }
    void run();

  private:
    struct record_need {
        std::int64_t depth;
        record_ref reference;
    };
    struct height_need {
        std::int64_t depth;
        patch_key_view key;
    };
    struct need_order {
        bool operator()(const record_need& a, const record_need& b) const noexcept;
        bool operator()(const height_need& a, const height_need& b) const noexcept;
    };

    void next_record();
    void next_heights();
    void read_bound(patch_key_view key);
    /// The only way by which a patch becomes one that the window meets, whoever has asked for it.
    void whole(patch_key_view key, std::int64_t depth);
    void beside(patch_key_view key, std::int64_t depth);
    void give(record_ref reference, const topology_record& record, std::int64_t depth);
    void schedule(record_ref reference, std::int64_t depth);
    void wait_for(record_ref named, record_ref follower);
    [[nodiscard]] bool room_meets(const topology_record& room) const;

    acquisition_facts& facts_;
    const acquisition_window& window_;
    window_reader& reader_;
    bool ground_alone_;
    membership_rect rectangle_{};
    std::set<record_need, need_order> pending_;
    std::set<record_ref, acquisition_record_order> scheduled_;
    std::set<height_need, need_order> heights_;
    // No list names the ring of a room, or the strips and links of a placed building. So a ring waits for its room, a
    // strip for its chains, and a link for its openings and portals.
    std::map<record_ref, std::vector<record_ref>, acquisition_record_order> waiting_;
    std::size_t footprints_ = 0;
};

} // namespace khaoz::worlddata::map
