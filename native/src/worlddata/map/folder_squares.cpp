#include "folder_squares.hpp"

#include "folder_numbers.hpp"
#include "folder_refusal.hpp"
#include "folder_square_plants.hpp"
#include "square_store.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <iterator>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map {
namespace {

bool before(square_place a, square_place b) noexcept { return place_order(a, b) < 0; }

template <typename Row> auto at_place(const std::vector<std::unique_ptr<Row>>& rows, square_place place) noexcept {
    return std::ranges::lower_bound(rows, place, before, [](const std::unique_ptr<Row>& row) { return row->place; });
}

template <typename Row> Row* found_at(const std::vector<std::unique_ptr<Row>>& rows, square_place place) noexcept {
    const auto found = at_place(rows, place);
    return found != rows.end() && (*found)->place == place ? found->get() : nullptr;
}

/// What one more row takes beside its content: the row itself, and its place in a list that grows by doubling.
template <typename Row> constexpr std::uint64_t row_bytes = sizeof(Row) + 3 * sizeof(std::unique_ptr<Row>);

bool inside(const square_window& window, square_place square) noexcept {
    return square.x >= window.first.x && square.x <= window.last.x && square.z >= window.first.z &&
           square.z <= window.last.z;
}

/// Refuses a window that holds no square, because "nothing there" would be the wrong answer to it.
void require_window(const square_window& window) {
    if (window.first.x > window.last.x || window.first.z > window.last.z)
        throw folder_refused({folder_fault::out_of_range, {folder_kind::world}});
}

/// Whether a failure says something about the file. The others say something about this moment or about the whole map.
bool is_damage(folder_fault fault) noexcept {
    return fault != folder_fault::over_budget && fault != folder_fault::out_of_memory &&
           fault != folder_fault::newer_revision;
}

template <typename Value> Value taken(folder_answer<Value>&& answer) {
    if (const auto* failure = std::get_if<folder_failure>(&answer))
        throw folder_refused(*failure);
    return std::get<Value>(std::move(answer));
}

/// Does work on one file, so that a failure without a name gets the name of this file.
template <typename Work> auto about(const folder_file& file, const Work& work) {
    return taken(folder_guarded(file, [&]() -> folder_answer<decltype(work())> { return work(); }));
}

template <typename Content> loaded_folder_piece<Content> local_piece(Content value, folder_budget& budget) {
    if (!budget.charge(sizeof(Content)))
        throw budget_exceeded{};
    return loaded_folder_piece<Content>(std::make_unique<const Content>(std::move(value)));
}

/// Runs work that has nothing to give but a failure.
template <typename Work> std::optional<folder_failure> failure_of(const Work& work) noexcept {
    const auto answer = folder_guarded({folder_kind::world}, [&]() -> folder_answer<bool> {
        const std::optional<folder_failure> failure = work();
        if (failure)
            return *failure;
        return true;
    });
    const auto* failure = std::get_if<folder_failure>(&answer);
    return failure == nullptr ? std::nullopt : std::optional(*failure);
}

[[noreturn]] void refuse_number(const held_number& held, square_place square) {
    folder_failure failure{folder_fault::number_refused, {folder_kind::things, square}};
    failure.line = held.line;
    failure.number = held.number;
    throw folder_refused(failure);
}

/// Collects squares that rows name, each of them once in the end.
class place_list {
  public:
    explicit place_list(folder_budget& budget) noexcept : budget_(budget) {}
    place_list(const place_list&) = delete;
    place_list& operator=(const place_list&) = delete;
    ~place_list() { budget_.release(charged_); }

    void add(square_place place) {
        // Room for the list and for its older half while it grows.
        constexpr std::uint64_t room = 3 * sizeof(square_place);
        if (!budget_.charge(room))
            throw folder_refused({folder_fault::over_budget, {folder_kind::world}});
        charged_ += room;
        places_.push_back(place);
    }
    [[nodiscard]] const std::vector<square_place>& sorted() {
        std::ranges::sort(places_, before);
        const auto twice = std::ranges::unique(places_);
        places_.erase(twice.begin(), twice.end());
        return places_;
    }

  private:
    folder_budget& budget_;
    std::uint64_t charged_ = 0;
    std::vector<square_place> places_;
};

struct region_range {
    square_place first;
    square_place last;
};

/// The regions that a stretch of metres touches.
region_range regions_around(const square_window& window, double margin) noexcept {
    constexpr double region_metres = square_metres * region_squares;
    const auto region = [](double metres) {
        return static_cast<std::int32_t>(std::clamp(std::floor(metres / region_metres), -4097.0, 4096.0));
    };
    const auto low = [&](std::int32_t square) { return region(square * double{square_metres} - margin); };
    const auto high = [&](std::int32_t square) { return region((square + 1.0) * square_metres + margin); };
    return {{low(window.first.x), low(window.first.z)}, {high(window.last.x), high(window.last.z)}};
}

} // namespace

folder_squares::folder_squares(const opened_folder& map, const square_store& store, folder_budget& budget) noexcept
    : map_(map.map()), budget_(budget), opened_(&map), store_(&store) {}

const row_form& folder_squares::form() {
    if (opened_ != nullptr)
        return opened_->form();
    if (!form_) {
        budget_scope charged(budget_);
        // The texts are parts of map.json, and each is built once more.
        if (!budget_.charge(2 * map_.settings().retained_bytes()))
            throw folder_refused({folder_fault::over_budget, {folder_kind::settings}});
        form_.emplace(map_.settings().members());
        charged.keep(form_->retained_bytes());
        retained_ += form_->retained_bytes();
    }
    return *form_;
}

loaded_region* folder_squares::region_at(square_place region) {
    if (auto* known = found_at(regions_, region))
        return known;
    budget_scope charged(budget_);
    if (!budget_.charge(row_bytes<loaded_region>))
        throw folder_refused({folder_fault::over_budget, {folder_kind::region, region}});
    const folder_file name{folder_kind::region, region};
    auto answer = folder_guarded(name, [&]() -> folder_answer<loaded_folder_piece<region_page>> {
        if (store_ != nullptr)
            return loaded_folder_piece<region_page>(taken(store_->region(*opened_, region, budget_)));
        auto page = taken(map_.region(region, budget_));
        return page ? local_piece(std::move(*page), budget_) : loaded_folder_piece<region_page>{};
    });
    auto row = std::make_unique<loaded_region>();
    row->place = region;
    if (const auto* failure = std::get_if<folder_failure>(&answer)) {
        if (!is_damage(failure->fault))
            throw folder_refused(*failure);
        row->damage = *failure;
    } else {
        row->page = std::get<loaded_folder_piece<region_page>>(std::move(answer));
        if (!row->page)
            return nullptr;
    }
    const auto kept = row_bytes<loaded_region> + row->page.kept();
    const auto local = row_bytes<loaded_region> + row->page.local_bytes();
    auto* added = regions_.insert(at_place(regions_, region), std::move(row))->get();
    charged.keep(kept);
    retained_ += local;
    return added;
}

void folder_squares::read_content(loaded_square& square, const square_entry& entry) {
    if (store_ != nullptr) {
        square.things = loaded_folder_piece<things_piece>(taken(store_->things(*opened_, entry, budget_)));
        square.cached_ground = taken(store_->cached_ground(map_, entry, budget_));
        if (!square.cached_ground)
            square.ground = loaded_folder_piece<ground_piece>(taken(store_->ground(*opened_, entry, budget_)));
        return;
    }
    const auto map_id = std::string_view(map_.start().map_id);
    const auto read = [&](const folder_file& name, const file_ref& file, const auto& parse) {
        return about(name, [&] { return local_piece(parse(taken(map_.read(name, file, budget_))), budget_); });
    };
    if (entry.things)
        square.things = read({folder_kind::things, square.place}, *entry.things, [&](folder_bytes file) {
            return read_things_piece(std::move(file), square.place, map_id, form(), budget_);
        });
    if (entry.ground)
        square.ground = read({folder_kind::ground, square.place}, *entry.ground, [&](folder_bytes file) {
            return read_ground_piece(std::move(file), square.place, map_id, budget_);
        });
}

void folder_squares::make_room_for_check() {
    if (unchecked_.size() < unchecked_.capacity())
        return;
    const auto before = unchecked_.capacity() * sizeof(const loaded_square*);
    const auto behind = 2 * before + 8 * sizeof(const loaded_square*);
    if (!budget_.charge(behind))
        throw folder_refused({folder_fault::over_budget, {folder_kind::world}});
    retained_ += behind;
    unchecked_.reserve(behind / sizeof(const loaded_square*));
    budget_.release(before);
    retained_ -= before;
}

std::optional<folder_failure> folder_squares::add_square(square_place square) {
    if (const auto* known = found_at(squares_, square))
        return known->damage;
    const auto* region = region_at(region_of(square));
    if (region == nullptr)
        return std::nullopt;
    if (region->damage)
        return region->damage;
    const auto* entry = region->page->square(square);
    if (entry == nullptr)
        return std::nullopt;
    static_cast<void>(form());
    make_room_for_check();

    budget_scope charged(budget_);
    if (!budget_.charge(row_bytes<loaded_square>))
        throw folder_refused({folder_fault::over_budget, {folder_kind::things, square}});
    auto row = std::make_unique<loaded_square>();
    row->place = square;
    auto damage = failure_of([&]() -> std::optional<folder_failure> {
        read_content(*row, *entry);
        return std::nullopt;
    });
    if (damage && !is_damage(damage->fault))
        throw folder_refused(*damage);
    if (damage) {
        row->things = {};
        row->release_ground_source();
        row->damage = damage;
    }
    // A row without a file and without a digest only says that something reaches into the square.
    const bool any = entry->things || entry->ground ||
                     std::ranges::any_of(entry->digests, [](const auto& digest) { return digest.has_value(); });
    row->state = damage ? square_state::damaged : any ? square_state::loaded : square_state::empty;
    const auto kept = row_bytes<loaded_square> + row->things.kept() + row->ground.kept() + row->cached_ground.kept();
    const auto local = row_bytes<loaded_square> + row->things.local_bytes() + row->ground.local_bytes();
    unchecked_.push_back(squares_.insert(at_place(squares_, square), std::move(row))->get());
    charged.keep(kept);
    retained_ += local;
    return damage;
}

const reach_page* folder_squares::reach_of(square_place square) {
    auto* region = region_at(region_of(square));
    if (region == nullptr || region->damage)
        return nullptr;
    if (!region->reach_read) {
        const folder_file name{folder_kind::reach, region->place};
        budget_scope charged_before(budget_);
        auto read = about(name, [&] {
            if (store_ != nullptr)
                return loaded_folder_piece<reach_page>(taken(store_->reach(*opened_, region->place, budget_)));
            auto page = taken(map_.reach(region->place, budget_));
            return page ? local_piece(std::move(*page), budget_) : loaded_folder_piece<reach_page>{};
        });
        charged_before.keep(read.kept());
        retained_ += read.local_bytes();
        region->reach = std::move(read);
        region->reach_read = true;
    }
    return region->reach.get();
}

template <typename Visit> void folder_squares::each_square(const square_window& window, const Visit& visit) {
    const auto low = region_of(window.first), high = region_of(window.last);
    for (const auto& entry : map_.start().regions) {
        const auto at = entry.place;
        if (at.x < low.x || at.x > high.x || at.z < low.z || at.z > high.z)
            continue;
        const auto* region = region_at(at);
        if (region == nullptr)
            continue;
        if (region->damage)
            throw folder_refused(*region->damage);
        for (const auto& row : region->page->squares)
            if (inside(window, row.place))
                visit(row.place);
    }
}

std::optional<folder_failure> folder_squares::load(square_place square) noexcept {
    return failure_of([&] { return add_square(square); });
}

std::optional<folder_failure> folder_squares::load_reach(square_place square) noexcept {
    return failure_of([&]() -> std::optional<folder_failure> {
        static_cast<void>(reach_of(square));
        return std::nullopt;
    });
}

std::optional<folder_failure> folder_squares::load(const square_window& window) noexcept {
    return failure_of([&]() -> std::optional<folder_failure> {
        require_window(window);
        std::optional<folder_failure> first;
        {
            const auto add_all = [&](place_list& places) {
                for (const auto square : places.sorted())
                    if (const auto failure = add_square(square); failure && !first)
                        first = failure;
            };
            place_list squares(budget_), owners(budget_), names(budget_);
            each_square(window, [&](square_place square) { squares.add(square); });
            add_all(squares);
            for (const auto square : squares.sorted())
                if (const auto* reach = reach_of(square))
                    for (const auto& thing : reach->things_of(square))
                        owners.add(thing.owner);
            add_all(owners);
            for (const auto owner : owners.sorted())
                squares.add(owner);
            for (const auto square : squares.sorted())
                if (const auto* reach = reach_of(square))
                    for (const auto& name : reach->names_of(square))
                        names.add(name.owner);
            add_all(names);
        }
        return first ? first : check_numbers();
    });
}

std::optional<folder_failure> folder_squares::load_touched(const square_window& window) noexcept {
    return failure_of([&]() -> std::optional<folder_failure> {
        require_window(window);
        place_list squares(budget_);
        each_square(window, [&](square_place square) { squares.add(square); });
        for (const auto square : squares.sorted()) {
            if (auto failure = add_square(square))
                return failure;
            static_cast<void>(reach_of(square));
        }
        return check_numbers();
    });
}

void folder_squares::read_plants(loaded_region& region, const settings_layer& layer) {
    const auto named = std::ranges::find(region.page->plants, layer.number, &numbered_file::n);
    if (named == region.page->plants.end())
        return;
    const auto& file = named->file;
    using layer_plants = loaded_region::layer_plants;
    const auto at = std::ranges::lower_bound(region.plants, layer.number, {}, &layer_plants::layer);
    if (at != region.plants.end() && at->layer == layer.number)
        return;
    budget_scope charged(budget_);
    const folder_file name{folder_kind::plants, region.place, layer.number};
    if (!budget_.charge(3 * sizeof(layer_plants)))
        throw folder_refused({folder_fault::over_budget, name});
    auto piece = about(name, [&] {
        if (store_ != nullptr)
            return loaded_folder_piece<plants_piece>(
                taken(store_->plants(*opened_, region.place, layer, file, budget_)));
        auto read =
            read_region_plants(taken(map_.read(name, file, budget_)), name, file, map_.start().map_id, layer, budget_);
        return local_piece(std::move(read), budget_);
    });
    const auto kept = 3 * sizeof(layer_plants) + piece.kept();
    const auto local = 3 * sizeof(layer_plants) + piece.local_bytes();
    region.plants.insert(at, {layer.number, std::move(piece)});
    charged.keep(kept);
    retained_ += local;
}

std::optional<folder_failure> folder_squares::load_plants(const square_window& window, float reach) noexcept {
    return failure_of([&]() -> std::optional<folder_failure> {
        require_window(window);
        if (!(reach >= 0))
            throw folder_refused({folder_fault::out_of_range, {folder_kind::world}});
        for (const auto& layer : map_.settings().layers()) {
            // A chunk belongs to the region of its first corner, so one that begins next door can stand in the window.
            const auto range = regions_around(window, 32.0 * layer.cell_size + reach);
            for (const auto& entry : map_.start().regions) {
                const auto at = entry.place;
                if (at.x < range.first.x || at.x > range.last.x || at.z < range.first.z || at.z > range.last.z)
                    continue;
                auto* region = region_at(at);
                if (region == nullptr)
                    continue;
                if (region->damage)
                    return region->damage;
                read_plants(*region, layer);
            }
        }
        return std::nullopt;
    });
}

std::optional<folder_failure> folder_squares::load_plants_of(square_place region, std::int32_t layer) noexcept {
    return failure_of([&]() -> std::optional<folder_failure> {
        const auto& layers = map_.settings().layers();
        const auto row = std::ranges::find(layers, layer, &settings_layer::number);
        auto* loaded = row != layers.end() ? region_at(region) : nullptr;
        if (loaded == nullptr)
            return std::nullopt;
        if (loaded->damage)
            return loaded->damage;
        read_plants(*loaded, *row);
        return std::nullopt;
    });
}

square_state folder_squares::state(square_place square) const noexcept {
    if (const auto* known = find(square))
        return known->state;
    const auto place = region_of(square);
    const auto* entry = map_.start().region(place);
    if (entry == nullptr || !entry->region)
        return square_state::empty;
    const auto* known = region(place);
    if (known == nullptr)
        return square_state::not_loaded;
    if (known->damage)
        return square_state::damaged;
    return known->page->square(square) == nullptr ? square_state::empty : square_state::not_loaded;
}

const loaded_square* folder_squares::find(square_place square) const noexcept { return found_at(squares_, square); }

const loaded_region* folder_squares::region(square_place region) const noexcept { return found_at(regions_, region); }

std::optional<folder_failure> folder_squares::check_numbers() noexcept {
    return failure_of([&]() -> std::optional<folder_failure> {
        if (!wrong_number_)
            add_numbers();
        return wrong_number_;
    });
}

void folder_squares::add_numbers() {
    try {
        for (const auto& region : regions_) {
            if (std::exchange(region->numbers_checked, true) || region->damage)
                continue;
            for (std::int32_t n = 0; n < region_squares * region_squares; ++n) {
                const square_place square{region->place.x * region_squares + n % region_squares,
                                          region->place.z * region_squares + n / region_squares};
                if (region->page->square(square) == nullptr)
                    check_given(square, 0);
            }
        }
        // A square leaves the list when it is done, so a load that runs out of memory here forgets nothing.
        for (; !unchecked_.empty(); unchecked_.pop_back()) {
            const auto& square = *unchecked_.back();
            if (square.state == square_state::damaged)
                continue;
            check_given(square.place, square.things ? square.things->mark : 0);
            if (square.things)
                for (const auto& held : square.things->numbers)
                    add_number(held, square.place);
        }
    } catch (const folder_refused& refused) {
        if (refused.detail.fault == folder_fault::number_refused)
            wrong_number_ = refused.detail;
        throw;
    }
}

void folder_squares::check_given(square_place square, std::int32_t mark) {
    const auto first = number_of({square, mark + 1}), last = number_of({square, last_square_count});
    if (!numbers_ || !first || !last)
        return;
    if (const auto at = numbers_->lower_bound(*first); at != numbers_->end() && at->first <= *last)
        refuse_number(*at->second.held, at->second.square);
}

void folder_squares::add_number(const held_number& held, square_place square) {
    if (const auto given = given_by(held.number)) {
        // Only a square that has been read can say how many numbers it has given. A damaged one cannot.
        const auto* maker = find(given->square);
        const auto known = state(given->square);
        if ((known == square_state::loaded || known == square_state::empty) &&
            given->count > (maker != nullptr && maker->things ? maker->things->mark : 0))
            refuse_number(held, square);
    } else if (held.number < 1 || held.number > map_.settings().old_mark()) {
        refuse_number(held, square);
    }
    if (!numbers_)
        numbers_.emplace();
    const auto at = numbers_->lower_bound(held.number);
    if (at == numbers_->end() || at->first != held.number) {
        constexpr std::uint64_t node = sizeof(number_table::value_type) + 4 * sizeof(void*);
        if (!budget_.charge(node))
            throw folder_refused({folder_fault::over_budget, {folder_kind::world}});
        retained_ += node;
        numbers_->emplace_hint(at, held.number, number_holder{&held, held.kept ? nullptr : &held, square});
        return;
    }
    // A number has one name, and at most one thing that lives.
    auto& holder = at->second;
    if (holder.held->name != held.name || (!held.kept && holder.alive != nullptr && holder.alive != &held))
        refuse_number(held, square);
    if (!held.kept)
        holder.alive = &held;
}

} // namespace khaoz::worlddata::map
