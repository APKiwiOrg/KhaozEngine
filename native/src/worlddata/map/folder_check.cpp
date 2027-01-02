#include "folder_check.hpp"

#include "folder_check_facts.hpp"
#include "folder_check_files.hpp"
#include "folder_check_links.hpp"
#include "folder_check_rooms.hpp"
#include "folder_refusal.hpp"
#include "map_expansion.hpp"
#include "map_expansion_input.hpp"
#include "map_tile_content.hpp"
#include "open_map.hpp"
#include "refusal_error.hpp"
#include "root_digest.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <limits>
#include <memory>
#include <string>
#include <tuple>
#include <utility>

namespace khaoz::worlddata::map {
namespace check {

fact_values& fact_values::raw(std::uint64_t value) {
    for (unsigned byte = 0; byte < 8; ++byte)
        bytes_.push_back(static_cast<char>((value >> (8 * byte)) & 0xffU));
    return *this;
}

short_digest fact_values::digest() const {
    const auto whole = sha256(std::as_bytes(std::span(bytes_)));
    short_digest result{};
    std::copy_n(whole.begin(), result.size(), result.begin());
    return result;
}

std::string_view fact_list::joined(std::initializer_list<std::string_view> name) {
    std::size_t size = name.size() - 1;
    for (const auto part : name)
        size += part.size();
    auto* const text = std::pmr::polymorphic_allocator<char>(&names_).allocate(size);
    auto* end = text;
    for (const auto& part : name) {
        if (&part != name.begin())
            *end++ = '\n';
        end = std::ranges::copy(part, end).out;
    }
    return {text, size};
}

void fact_list::sort() {
    std::ranges::sort(rows_, [](const fact& a, const fact& b) {
        return std::tie(a.kind, a.name, a.digest) < std::tie(b.kind, b.name, b.digest);
    });
}

} // namespace check

namespace {

using check::fact;
using check::fact_list;

/// The limits of a whole expansion guard a caller who opens a map to play it. A map of any size is converted once.
complete_map_expansion_options without_limits() {
    constexpr auto most = std::numeric_limits<std::int64_t>::max();
    constexpr auto many = std::numeric_limits<std::int32_t>::max();
    complete_map_expansion_options options;
    options.prefab_limits.maximum = {most, most, most, most, most, most, most, most, most, most};
    options.query_limits = {
        many, many, many, many, many, many, space_refinement_limits{many, many, many, many, many, many}};
    options.source_fingerprint = false;
    options.keep_enumeration = true;
    return options;
}

/// The most that a whole expansion takes beside the map that it reads. It copies no point of the map itself, and a
/// point out of a model is paid for with the bytes of its text.
std::uint64_t expansion_bytes(const prefab_expansion_work& work) noexcept {
    const auto things =
        work.instances + work.children + work.patches + work.records + work.bindings + work.overrides + work.transfers;
    return 3072 * static_cast<std::uint64_t>(things) + 64 * static_cast<std::uint64_t>(work.reference_edges) +
           4 * static_cast<std::uint64_t>(work.geometry_elements) + 8 * static_cast<std::uint64_t>(work.payload_bytes);
}

/// The sorted facts that rows give or that the whole map adds up to.
std::span<const fact> part_of(std::span<const fact> facts, bool products) noexcept {
    const auto split = std::ranges::lower_bound(facts, check_kind::object, {}, &fact::kind);
    return products ? std::span(split, facts.end()) : std::span(facts.begin(), split);
}

/// The sorted facts about squares and about the pages that list names.
std::span<const fact> page_part_of(std::span<const fact> facts) noexcept {
    const auto rows = part_of(facts, false);
    return {std::ranges::lower_bound(rows, check_kind::number, {}, &fact::kind), rows.end()};
}

complete_map_expansion expanded(const complete_map_expansion_result& result) {
    if (const auto* error = std::get_if<refusal>(&result))
        reject(*error);
    if (const auto* error = std::get_if<findings_refusal>(&result))
        reject(error->first);
    if (const auto* error = std::get_if<paint_capacity_refusal>(&result))
        reject(error->first);
    return std::get<complete_map_expansion>(result);
}

/// Runs the work on one of the two maps. What its types refuse becomes an answer, lack of memory does not.
template <typename Work> std::optional<check_failure> opened(bool source, const Work& work) {
    const auto failed = [&](const refusal& error) {
        if (error.reason == refusal_reason::out_of_memory)
            throw std::bad_alloc{};
        check_failure result{source, "map", check_subject(error), {}, error.reason, {}, {}, {}, {}, {}};
        result.cause = std::make_shared<const refusal>(error);
        return result;
    };
    try {
        work();
        return std::nullopt;
    } catch (const refusal_error& error) {
        return failed(error.detail);
    } catch (const digest_refusal_error& error) {
        return failed(error.detail);
    } catch (const folder_refused& error) {
        if (error.detail.fault == folder_fault::out_of_memory)
            throw std::bad_alloc{};
        if (error.detail.fault == folder_fault::over_budget)
            throw budget_exceeded{};
        const auto path = folder_path(error.detail.file).value_or("");
        return check_failure{source, "file", std::string_view(path), {}, {}, error.detail, {}, {}, {}, {}};
    }
}

/// Counts both lists, which are sorted, and gives the first fact that is not the same.
const fact* compare(std::span<const fact> old_facts, std::span<const fact> new_facts, check_report& report) {
    const auto place = [](const fact& row) { return std::tie(row.kind, row.name); };
    const fact* first = nullptr;
    auto a = old_facts.begin(), b = new_facts.begin();
    while (a != old_facts.end() || b != new_facts.end()) {
        if (a != old_facts.end() && a->choice) {
            // One row of the new map answers for all of them.
            const auto end = std::find_if(a, old_facts.end(), [&](const fact& row) { return place(row) != place(*a); });
            const bool found = b != new_facts.end() && place(*b) == place(*a);
            const bool same = found && std::ranges::find(a, end, b->digest, &fact::digest) != end;
            auto& count = report.kinds[static_cast<std::size_t>(a->kind)];
            ++(same ? count.equal : count.different);
            if (!same && first == nullptr)
                first = &*a;
            b += found ? 1 : 0;
            a = end;
            continue;
        }
        const bool only_old = b == new_facts.end() || (a != old_facts.end() && place(*a) < place(*b));
        const bool only_new = !only_old && (a == old_facts.end() || place(*b) < place(*a));
        const auto& shown = only_new ? *b : *a;
        auto& count = report.kinds[static_cast<std::size_t>(shown.kind)];
        if (!only_old && !only_new && a->digest == b->digest) {
            ++(a->approved ? count.approved : count.equal);
        } else {
            ++count.different;
            if (first == nullptr)
                first = &shown;
        }
        a += only_new ? 0 : 1;
        b += only_old ? 0 : 1;
    }
    return first;
}

/// The first fact that is not the same as the check says it.
std::optional<check_failure> failure_of(const fact* row, std::span<const written_file> files,
                                        const check_report& report) {
    if (row == nullptr)
        return std::nullopt;
    std::string name(row->name);
    std::ranges::replace(name, '\n', ' ');
    const auto more = row->name.substr(std::min(row->id().size() + 1, row->name.size()));
    const std::array kinds{name_of(row->kind), more.substr(0, more.find('\n'))};
    return check_failure{false,
                         name_of(row->kind),
                         std::string_view(name),
                         check::square_of(files, row->id(), kinds),
                         {},
                         {},
                         {},
                         report,
                         {},
                         {}};
}

/// A room of the old map that is not where it may be, with its parent or the room in its place.
check_failure wrong_room(const std::shared_ptr<const refusal>& cause) {
    check_failure failure{true, name_of(check_kind::record), cause->record_id(), {}, cause->reason, {}, {}, {}, {}, {}};
    if (!cause->related_record_id().view().empty())
        failure.target = check_target{name_of(check_kind::record), cause->related_record_id()};
    failure.cause = cause;
    return failure;
}

} // namespace

refusal_text check_subject(const refusal& error) {
    for (const auto* text : {&error.placement_id(), &error.entity_id(), &error.world_id(), &error.record_id(),
                             &error.surface_id(), &error.instance_id(), &error.field_path()})
        if (!text->view().empty())
            return *text;
    return {};
}

check_count check_report::sum() const noexcept {
    check_count sum;
    for (const auto& kind : kinds) {
        sum.equal += kind.equal;
        sum.approved += kind.approved;
        sum.different += kind.different;
    }
    return sum;
}

check_answer check_folder(std::shared_ptr<const map_lease> source, const map_links& links,
                          std::span<const written_file> files, const std::shared_ptr<const verified_assets>& models,
                          folder_budget& budget) {
    const budget_scope charges(budget);
    const fp::FpScope scope;
    const check::text_sizes sizes(files);
    conversion::conversion_memory memory(budget);
    fact_list old_facts(memory), new_facts(memory);
    check::folder_places places(memory);
    check::outline_moves moves;

    check::room_findings rooms;
    const auto add_products = [&](fact_list& facts, const std::shared_ptr<const map_expansion_input>& input,
                                  bool converted) {
        const auto options = without_limits();
        const budget_room counting(budget, 4 * sizes.rows + check::text_sizes::fixed);
        const budget_room room(budget, expansion_bytes(count_map_expansion(input, models, options.prefab_limits)));
        const auto whole = expanded(expand_map_input(input, models, options));
        check::add_products(facts, whole, {moves, converted}, scope);
        if (!converted)
            rooms = check::check_rooms(whole.product->context().source(), budget);
    };

    check_report report;
    // The old map is gone before the new one is opened, so the two never take their memory at the same time.
    if (auto failure = opened(true, [&] {
            const budget_room room(budget, sizes.typed() + sizes.reading());
            const auto input = load_expansion_input(map_lease::of(std::move(source)), false);
            moves = check::moves_of(*input);
            check::add_rows(old_facts, *input, {moves, false}, scope);
            check::add_old_rows(old_facts, *input);
            check::add_old_squares(old_facts, *input, links, moves, scope, memory, places);
            add_products(old_facts, input, false);
            old_facts.sort();
            report.transform_pins = check::count_transform_pins(*input, budget);
            report.attachment_pins = check::count_attachment_pins(*input->lease.picture().root, *models);
        }))
        return *failure;
    if (rooms.wrong)
        return wrong_room(rooms.wrong);
    report.right_rooms = rooms.right;
    report.unchecked_rooms = rooms.not_checked;

    const auto first_different = [&](bool products) {
        return failure_of(compare(part_of(old_facts.rows(), products), part_of(new_facts.rows(), products), report),
                          files, report);
    };
    std::optional<check_failure> different;
    if (auto failure = opened(false, [&] {
            const budget_room room(budget, sizes.typed());
            const auto map = [&] {
                const budget_room work(budget, sizes.reading());
                check::finished_files finished(files, budget);
                return check::reopen(finished, new_facts, places, models.get(), budget);
            }();
            check::add_rows(new_facts, *map.input, {moves, true}, scope);
            new_facts.sort();
            // The rows come first, because a row that is wrong has a name, and a map that does not resolve may have
            // none.
            different = first_different(false);
            if (different)
                return;
            add_products(new_facts, map.input, true);
            new_facts.sort();
            different = first_different(true);
            if (!different)
                different = places.compare(links, report);
        }))
        return *failure;
    if (different)
        return *different;
    // They move nothing in format 9, so they are no equal things.
    const auto rest = [&](check_kind kind, std::uint64_t number) {
        auto& equal = report.kinds[static_cast<std::size_t>(kind)].equal;
        equal -= std::min(equal, number);
    };
    const auto& resting = links.resting;
    rest(check_kind::transform, resting.transforms_inside + resting.transforms_without_owner);
    rest(check_kind::transfer, resting.transfers_without_building);
    rest(check_kind::roof, resting.roofs_without_object);
    if (report.unchecked_rooms > 0)
        return rooms_not_checked{report};
    return report;
}

check_answer check_folder_links(const open_map& source, std::span<const written_file> files,
                                const std::shared_ptr<const verified_assets>& models, folder_budget& budget) {
    const budget_scope charges(budget);
    const fp::FpScope scope;
    conversion::conversion_memory memory(budget);
    std::unique_ptr<map_links> links;
    fact_list old_facts(memory);
    check::folder_places places(memory);
    if (auto failure = opened(true, [&] {
            link_reader reader(budget, memory, source);
            const check::text_sizes sizes(files);
            const budget_room room(budget, sizes.typed() + sizes.reading());
            const auto input = load_expansion_input(source.lease(), false);
            for (const auto& patch : input->lease.picture().root->patches())
                reader.add_patch(patch);
            if (input->patches)
                for (const auto& row : input->patches->rows)
                    reader.add_patch(*row.patch);
            links = reader.finish(models, [&] {
                const auto add = [&](const map_tile_lists& lists) {
                    if (!lists.placements)
                        return;
                    for (const auto& row : *lists.placements)
                        if (row) {
                            const auto binding = row->support_binding.value_or(map_tile_binding{});
                            reader.add_object({lists.view(row->id).value_or(""), lists.view(row->asset_id),
                                               lists.view(binding.surface_id), lists.view(binding.space_id)});
                        }
                };
                if (input->whole)
                    add(*input->whole);
                for (const auto& tile : input->tiles)
                    add(tile->lists);
            });
            if (links->missing.names.empty())
                check::add_old_squares(old_facts, *input, *links, check::moves_of(*input), scope, memory, places);
            old_facts.sort();
        }))
        return *failure;
    if (!links->missing.names.empty()) {
        const auto& row = links->missing.names.front();
        check_failure failure{true, name_of(row.row), std::string_view(row.name), row.square, {}, {}, {}, {}, {}, {}};
        failure.target = check_target{name_of(row.target), std::string_view(row.target_name)};
        return failure;
    }
    check_report report;
    std::optional<check_failure> different;
    if (auto failure = opened(false, [&] {
            check::finished_files finished(files, budget);
            fact_list facts(memory);
            static_cast<void>(check::reopen(finished, facts, places, models.get(), budget));
            facts.sort();
            const auto* row = compare(page_part_of(old_facts.rows()), page_part_of(facts.rows()), report);
            different = places.compare(*links, report);
            // A thing in another square makes its page rows wrong as well, and those say less about the reason.
            if (row != nullptr)
                different = failure_of(row, files, report);
        }))
        return *failure;
    if (different)
        return *different;
    return report;
}

} // namespace khaoz::worlddata::map
