#pragma once

#include "acquisition_facts.hpp"
#include "effective_source_geometry.hpp"
#include "patch_ways.hpp"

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
    /// A surface that the window does not take in.
    virtual effective_surface look(std::string_view id) = 0;
    virtual void read(patch_key_view key, bool record_anchor) = 0;
    /// The records that touch a read patch, until the next question. None when the source does not know them.
    virtual std::span<const surface_incident_record> incidents(patch_key_view key) = 0;
    /// The records that may lie over the window and that no list of a patch names, until the next question. Only a ring
    /// may be one that does not.
    virtual std::span<const surface_incident_record> over(const membership_rect& window) = 0;
    /// True when the window lies over the patch, whatever its filters say.
    virtual bool meets(const surface_patch& patch) = 0;
    /// The slots that the footprints of the window need as floors and ceilings and that nobody has asked for. What was
    /// read for lines alone counts as not asked for.
    virtual std::vector<patch_key_view> bounds(const acquisition_keys& for_lines) = 0;
    virtual void check_depth(std::int64_t depth) = 0;
    virtual void reserve(std::uint64_t bytes) = 0;
};

/// Chooses the records of a window. A patch that the window meets brings all its records and asks what touches it.
/// Any other patch is read for a record, for heights or for a bound, and brings what the window needs of it and what
/// lies over the window.
class window_expansion {
  public:
    window_expansion(acquisition_facts& facts, const acquisition_request& request, const acquisition_window& window,
                     window_reader& reader);

    /// Takes in a patch that the search has found, or an empty slot that it has covered.
    void found(patch_key_view key) {
        ways_.reach(facts_.key(key), 0);
        whole(key, 0);
    }
    void run();

  private:
    struct record_need {
        std::int64_t depth;
        record_ref reference;
    };
    struct patch_need {
        std::int64_t depth;
        patch_key_view key;
    };
    struct need_order {
        bool operator()(const record_need& a, const record_need& b) const noexcept;
        bool operator()(const patch_need& a, const patch_need& b) const noexcept;
    };

    /// The records that wait for one patch, each once, in the order in which they came.
    struct standing_records {
        std::map<record_ref, std::int64_t, acquisition_record_order> depths;
        std::vector<const std::pair<const record_ref, std::int64_t>*> in_order;
    };

    void take_over(record_ref reference);
    void next_record();
    void next_heights();
    void next_carriers();
    void read_bound(patch_key_view key);
    void arrive(patch_key_view key, std::int64_t depth);
    /// A patch that was read only for the line of a wall is now needed for its own sake.
    void ask(patch_key_view key, std::int64_t depth);
    /// True for a patch that the window meets and that its scene did not read whole.
    [[nodiscard]] bool withheld(patch_key_view key) const;
    /// The only way by which a patch becomes one that the window meets, whoever has asked for it.
    void whole(patch_key_view key, std::int64_t depth);
    void beside(patch_key_view key, std::int64_t depth);
    void give(record_ref reference, const topology_record& record, std::int64_t depth);
    void schedule(record_ref reference, std::int64_t depth, patch_key_view from);
    /// Takes up what waits as soon as its patch has a way within the limit, and refuses the window when none has.
    void take_nearer();
    /// Takes a record of a patch beside the window as soon as it lies over the window, and a ring as soon as the window
    /// holds its room.
    void follow(const record_need& need, const topology_record& record);
    /// Asks again for what stands on records of a patch that is here now.
    void settle(patch_key_view key);
    /// True when the slot of a patch or one of the eight slots around it lies under the window.
    [[nodiscard]] bool is_near(patch_key_view key) const;
    [[nodiscard]] bool lies_over(const topology_record& record) const;
    [[nodiscard]] const effective_surface& look(std::string_view id);

    acquisition_facts& facts_;
    const acquisition_window& window_;
    window_reader& reader_;
    bool ground_alone_;
    std::int64_t record_depth_;
    membership_rect rectangle_{};
    std::set<record_need, need_order> pending_;
    std::set<record_ref, acquisition_record_order> scheduled_;
    std::set<patch_need, need_order> heights_;
    // No list names the ring of a room, so a ring waits for its room.
    std::map<record_ref, std::vector<record_ref>, acquisition_record_order> rings_;
    // No list knows a wall by the real place of its lines. So each patch that is read for its own sake has them read
    // too. A patch that was read only for such a line asks only for those near the window, so no row leads on.
    std::map<patch_key_view, standing_records, surface_detail::key_less> standing_;
    std::set<patch_need, need_order> carriers_;
    acquisition_keys read_for_carriers_;
    // The limit counts the changes of patch on the way to a patch. The depth of a need counts the names on its way, and
    // orders the reads.
    patch_ways ways_;
    // A shorter way can come after a longer one, so a patch that is too far waits until no other record leads on.
    std::vector<record_need> far_;
    record_places places_;
    std::optional<effective_surface> looked_;
    std::size_t footprints_ = 0;
};

} // namespace khaoz::worlddata::map
