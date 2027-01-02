#include "folder_paint_homes.hpp"

#include "folder_homes.hpp"
#include "folder_page_sources.hpp"
#include "folder_refusal.hpp"
#include "map_text.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <ranges>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

enum class walked : std::uint8_t { no, on_the_way, done };

class paint_walk {
  public:
    paint_walk(std::span<const painted_lead> leads, const paint_neighbours& others, std::pmr::memory_resource* memory)
        : leads_(leads), others_(others), homes_(leads.size(), std::nullopt, memory),
          states_(leads.size(), walked::no, memory), way_(memory) {}

    std::pmr::vector<std::optional<square_place>> find() {
        for (std::size_t at = 0; at < leads_.size(); ++at)
            if (states_[at] == walked::no)
                walk_from(at);
        return std::move(homes_);
    }

  private:
    void walk_from(std::size_t start) {
        way_.clear();
        auto home = end_of_the_way(start);
        for (const auto at : way_ | std::views::reverse) {
            if (!home)
                home = others_.span(leads_[at]);
            homes_[at] = home;
            states_[at] = walked::done;
        }
    }

    std::optional<square_place> end_of_the_way(std::size_t at) {
        while (true) {
            states_[at] = walked::on_the_way;
            way_.push_back(at);
            const auto next = std::ranges::lower_bound(leads_, leads_[at].floor, ordinal_less{}, &painted_lead::paint);
            if (next == leads_.end() || next->paint != leads_[at].floor)
                return others_.floor(leads_[at]);
            const auto to = static_cast<std::size_t>(next - leads_.begin());
            if (states_[to] == walked::done)
                return homes_[to];
            if (states_[to] == walked::on_the_way)
                return home_of_circle(to);
            at = to;
        }
    }

    std::optional<square_place> home_of_circle(std::size_t first) const {
        std::pmr::vector<std::size_t> circle(std::ranges::find(way_, first), way_.end(), way_.get_allocator());
        std::ranges::sort(circle);
        for (const auto at : circle)
            if (const auto home = others_.span(leads_[at]))
                return home;
        return std::nullopt;
    }

    std::span<const painted_lead> leads_;
    const paint_neighbours& others_;
    std::pmr::vector<std::optional<square_place>> homes_;
    std::pmr::vector<walked> states_;
    std::pmr::vector<std::size_t> way_;
};

[[noreturn]] void refuse_place(folder_failure failure, const canonical_object& paint, std::string_view floor) {
    const auto kind = thing_kind_names[static_cast<std::size_t>(thing_kind::surface)];
    failure.names = std::make_shared<const failure_names>(failure_names{
        {kind, canonical_decoded(paint.at("id"))}, named_thing{kind, canonical_decoded(floor)}});
    throw folder_refused(std::move(failure));
}

} // namespace

std::string_view painted_floor_in(const canonical_object& floor) {
    const auto target = floor.find("paintTargetSurfaceId");
    const bool paints = floor.find("role") == R"("PaintOverride")" && target && *target != "null" && *target != R"("")";
    return paints ? *target : std::string_view{};
}

std::pmr::vector<std::optional<square_place>>
paint_homes(std::span<const painted_lead> leads, const paint_neighbours& others, std::pmr::memory_resource* memory) {
    return paint_walk(leads, others, memory).find();
}

void require_paint_beside_floors(const map_pieces& pieces, const name_table& names, const page_sources& sources) {
    // A name that nobody living has is refused where all names are looked up.
    const auto home_of = [&](std::string_view floor) -> const id_entry* {
        const auto* home = names.find(thing_kind::surface, floor);
        return home == nullptr || home->kept ? nullptr : home;
    };
    for (const auto text : pieces.settings.surfaces()) {
        const canonical_object row(text);
        if (const auto floor = painted_floor_in(row); !floor.empty() && home_of(floor) != nullptr)
            refuse_place({folder_fault::other_owner, {folder_kind::settings}}, row, floor);
    }
    for (const auto& square : pieces.squares) {
        const auto rows = square.of(thing_list::surface);
        for (std::size_t at = 0; at < rows.size(); ++at) {
            const canonical_object row(rows[at]);
            const auto floor = painted_floor_in(row);
            if (floor.empty() || sources.pose("Surface", canonical_decoded(row.at("id"))))
                continue;
            const auto* home = home_of(floor);
            const auto span = row.find("indoorSpan");
            const bool in_settings = pieces.settings.surface_digest(floor) != nullptr;
            if (home != nullptr ? home->square == square.place : !in_settings || (span && *span != "null"))
                continue;
            const auto place = square.row_of(thing_list::surface, at);
            folder_failure failure{folder_fault::other_owner, place.file};
            failure.line = place.line();
            refuse_place(std::move(failure), row, floor);
        }
    }
}

} // namespace khaoz::worlddata::map
