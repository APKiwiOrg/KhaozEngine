#include "support_reach.hpp"

#include "membership_cold_geometry.hpp"
#include "space_geometry.hpp"
#include "space_links.hpp"

#include <algorithm>
#include <numeric>
#include <set>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

[[nodiscard]] bool at_opening(const membership_cold_view& input, const horizontal_opening& opening, exact_xz point) {
    const auto* surface = input.indexed().surface(opening.patch.surface_id);
    if (surface == nullptr) {
        space_refusal cause{refusal_reason::reference_missing};
        cause.detail.surface_id(opening.patch.surface_id);
        throw membership_cold_failure{membership_status::missing_geometry, cause};
    }
    lattice_cell cell;
    if (cell_under(surface->ground.frame, point, cell) != exact_status::ok)
        throw membership_cold_failure{membership_status::not_representable, {}};
    return patch_for_cell(surface->ground.id, cell) == opening.patch &&
           std::ranges::find(opening.slot_cells, slot_cell(cell.x, cell.z)) != opening.slot_cells.end();
}

/// What the asked point says about each portal and opening. Many links may name one of them.
class place_answers {
  public:
    template <typename Ask> [[nodiscard]] bool at(const topology_record* place, Ask ask) {
        const auto [answer, fresh] = known_.try_emplace(place);
        if (fresh)
            answer->second = ask();
        return answer->second;
    }

  private:
    std::map<const topology_record*, bool> known_;
};

record_ref witness_ref(const map_effective_view& view, const topology_record& record) {
    const auto* found = view.record_witness(record.id);
    if (found == nullptr)
        throw membership_cold_failure{membership_status::missing_geometry, {}};
    return found->reference;
}

/// A record that joins two owners at the asked point, by its rank among those records.
struct reach_join {
    std::size_t rank;
    std::string_view first;
    std::string_view second;
    record_ref via;
    /// Only a link can also be reached through the footprints that its openings bound.
    const vertical_link* link = nullptr;

    [[nodiscard]] std::span<const record_ref> openings() const noexcept {
        return link == nullptr ? std::span<const record_ref>{} : link->openings;
    }
};

/// Finds the owners in reach as if every join were tried in rank order, round after round, until nothing changes. A
/// join waits for its owners and openings, so that each one is tried once more only when it can succeed.
class reach_walk {
  public:
    reach_walk(const membership_cold_view& input, std::span<const topology_record* const> footprints,
               std::string_view owner)
        : input_(input), footprints_(footprints), reached_{{owner, std::nullopt}} {}

    void meet(const reach_join& join) {
        joins_.push_back(join);
        if (reached_.contains(join.first) || reached_.contains(join.second)) {
            pass(join);
            return;
        }
        if (join.link != nullptr) {
            read_bounds();
            if (std::ranges::any_of(join.openings(), [&](record_ref ref) { return open_.contains(ref); })) {
                pass(join);
                return;
            }
            if (refused_)
                throw *refused_;
        }
        by_owner_[join.first].push_back(join.rank);
        by_owner_[join.second].push_back(join.rank);
        for (const auto ref : join.openings())
            by_opening_[ref].push_back(join.rank);
    }

    [[nodiscard]] reachable_support finish() && {
        met_ = true;
        while (!next_.empty()) {
            now_.swap(next_);
            while (!now_.empty()) {
                const auto rank = *now_.begin();
                now_.erase(now_.begin());
                pass(joins_[rank]);
            }
        }
        return std::move(reached_);
    }

  private:
    /// The openings that bound the footprints of each owner, up to the first footprint whose owner is refused.
    void read_bounds() {
        if (std::exchange(bounds_read_, true))
            return;
        for (const auto* row : footprints_) {
            const auto& footprint = std::get<space_footprint>(row->value);
            std::string_view owner;
            try {
                owner = support_owner(input_, footprint.space);
            } catch (const membership_cold_failure& failure) {
                refused_ = failure;
                require_memory(*refused_);
                return;
            }
            for (const auto* bound : {&footprint.lower, &footprint.upper})
                if (bound->opening) {
                    bounds_[owner].push_back(*bound->opening);
                    if (reached_.contains(owner))
                        open_.insert(*bound->opening);
                }
        }
    }

    void pass(const reach_join& join) {
        reach(join.first, join);
        reach(join.second, join);
    }

    void reach(std::string_view owner, const reach_join& join) {
        if (!reached_.try_emplace(owner, join.via).second)
            return;
        if (const auto waiting = by_owner_.find(owner); waiting != by_owner_.end())
            wake(waiting->second, join.rank);
        if (const auto bounds = bounds_.find(owner); bounds != bounds_.end())
            for (const auto ref : bounds->second)
                if (open_.insert(ref).second)
                    if (const auto waiting = by_opening_.find(ref); waiting != by_opening_.end())
                        wake(waiting->second, join.rank);
    }

    /// A join behind the one that passed is still ahead in this round, any other has to wait for the next.
    void wake(std::span<const std::size_t> ranks, std::size_t passed) {
        for (const auto rank : ranks)
            (met_ && rank > passed ? now_ : next_).insert(rank);
    }

    const membership_cold_view& input_;
    std::span<const topology_record* const> footprints_;
    reachable_support reached_;
    std::vector<reach_join> joins_;
    std::map<std::string_view, std::vector<std::size_t>> by_owner_;
    std::map<std::string_view, std::vector<record_ref>> bounds_;
    std::map<record_ref, std::vector<std::size_t>, record_reference_less> by_opening_;
    std::set<record_ref, record_reference_less> open_;
    std::set<std::size_t> now_, next_;
    std::optional<membership_cold_failure> refused_;
    bool bounds_read_ = false;
    bool met_ = false;
};

} // namespace

std::string_view support_owner(const membership_cold_view& input, record_ref target) {
    const auto* record = cold_value(cold_record(input.indexed(), target, "MapSpaceDoc"));
    const auto index = input.spaces().find(record->id);
    if (index != no_space && input.spaces()[index].owner != no_space)
        return input.spaces()[input.spaces()[index].owner].record->id;
    space_walk walk;
    const auto walked = space_chain(input.indexed(), *record, space_link::alias, input.spaces().spaces().size(), walk);
    if (const auto* failure = std::get_if<space_refusal>(&walked))
        throw membership_cold_failure{project_membership_refusal(*failure), *failure};
    return std::get<std::span<const topology_record* const>>(walked).back()->id;
}

reachable_support support_reachable(const fp::FpScope& fp, const membership_cold_view& input, std::string_view owner,
                                    std::span<const topology_record* const> footprints, exact_xz point,
                                    support_reach_work* work) {
    const auto& view = input.indexed();
    reach_walk walk(input, footprints, owner);
    support_reach_work own;
    auto& count = work == nullptr ? own : *work;
    place_answers places;
    const auto at_portal = [&](const topology_record* row) {
        return places.at(row, [&] {
            const auto& portal = std::get<cave_portal>(row->value);
            return cold_value(cold_portal_incident(fp, view, portal, point, &count.segments));
        });
    };
    const auto at_hatch = [&](const topology_record* row) {
        return places.at(row, [&] {
            ++count.openings;
            return at_opening(input, std::get<horizontal_opening>(row->value), point);
        });
    };
    std::size_t rank = 0;
    for (const auto* row : input.ordered()) {
        if (const auto* portal = std::get_if<cave_portal>(&row->value); portal != nullptr && at_portal(row)) {
            const auto from = support_owner(input, portal->from_space), to = support_owner(input, portal->to_space);
            walk.meet({rank++, from, to, witness_ref(view, *row)});
        }
        const auto* link = std::get_if<vertical_link>(&row->value);
        if (link == nullptr)
            continue;
        const bool opening = std::ranges::any_of(link->openings, [&](record_ref ref) {
            return at_hatch(cold_value(cold_record(view, ref, "MapHorizontalOpening")));
        });
        if (!opening && !std::ranges::any_of(link->portals, [&](record_ref ref) {
                return at_portal(cold_value(cold_record(view, ref, "MapCavePortal")));
            }))
            continue;
        const auto upper = support_owner(input, link->upper_space), lower = support_owner(input, link->lower_space);
        walk.meet({rank++, upper, lower, witness_ref(view, *row), link});
    }
    return std::move(walk).finish();
}

bool one_support_seam_owner(const fp::FpScope& fp, const membership_cold_view& input,
                            std::span<const support_candidate> highest, exact_xz point) {
    std::vector<const surface_seam*> incident;
    const auto edge_matches = [&](const surface_edge_ref& edge) {
        const auto from = cold_value(cold_vertex(fp, input.indexed(), edge.from));
        const auto to = cold_value(cold_vertex(fp, input.indexed(), edge.to));
        return on_segment(fp, point, from, to);
    };
    for (const auto* record : input.ordered())
        if (const auto* seam = std::get_if<surface_seam>(&record->value);
            seam != nullptr && edge_matches(seam->first) && edge_matches(seam->second))
            incident.push_back(seam);
    std::vector<patch_key_view> patches;
    patches.reserve(highest.size() + 2 * incident.size());
    for (const auto& row : highest)
        patches.push_back(row.face.patch);
    for (const auto* seam : incident) {
        patches.push_back(seam->first.patch);
        patches.push_back(seam->second.patch);
    }
    arrival_groups groups;
    groups.build(patches.size(), [&](std::size_t a, std::size_t b) { return key_compare(patches[a], patches[b]); });
    std::vector<std::size_t> joined(patches.size());
    std::iota(joined.begin(), joined.end(), std::size_t{0});
    const auto root = [&](std::size_t rank) {
        auto at = groups.first(rank);
        while (joined[at] != at)
            at = joined[at] = joined[joined[at]];
        return at;
    };
    for (std::size_t i = highest.size(); i < patches.size(); i += 2) {
        const auto one = root(i), other = root(i + 1);
        joined[std::max(one, other)] = std::min(one, other);
    }
    for (std::size_t i = 1; i < highest.size(); ++i)
        if (root(i) != root(0))
            return false;
    return true;
}

} // namespace khaoz::worlddata::map
