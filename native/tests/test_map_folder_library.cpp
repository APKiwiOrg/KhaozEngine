#include "map_folder_copy.hpp"
#include "map_loose_pieces.hpp"

#include "worlddata/map/folder_library.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <barrier>
#include <cstdint>
#include <filesystem>
#include <map>
#include <memory>
#include <optional>
#include <ostream>
#include <set>
#include <string>
#include <string_view>
#include <thread>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

constexpr std::uint64_t no_limit = 1ULL << 40U;

/// A window that reads every file of its map and holds all of them, as a product holds what it was made from.
class whole_window {
  public:
    explicit whole_window(std::uint64_t limit = no_limit) : budget_(limit) {}

    void open(folder_library& library) { keep(library.open(budget_), map_); }
    /// Opens the map without a limit, so that only the files have to fit into the room of the window.
    void open_aside(folder_library& library) { keep(library.open(aside_), map_); }
    void read(const square_store& store) {
        if (failure_)
            return;
        for (const auto& entry : map_->map().start().regions) {
            if (!keep(store.reach(*map_, entry.place, budget_), reach_.emplace_back()) ||
                !keep(store.region(*map_, entry.place, budget_), regions_.emplace_back()))
                return;
            if (reach_.back())
                add_text({folder_kind::reach, entry.place}, reach_.back()->file);
            if (!regions_.back())
                continue;
            for (const auto& square : regions_.back()->squares) {
                if (!keep(store.things(*map_, square, budget_), things_.emplace_back()) ||
                    !keep(store.ground(*map_, square, budget_), ground_.emplace_back()))
                    return;
                if (things_.back())
                    add_text({folder_kind::things, square.place}, things_.back()->file);
                if (ground_.back())
                    add_text({folder_kind::ground, square.place}, ground_.back()->file);
            }
        }
    }
    void finish() {
        if (!failure_)
            failure_ = map_->superseded(budget_);
    }

    [[nodiscard]] const opened_folder& map() const { return *map_; }
    [[nodiscard]] const folder_budget& budget() const noexcept { return budget_; }
    [[nodiscard]] const std::optional<folder_failure>& failure() const noexcept { return failure_; }
    [[nodiscard]] std::string words() const { return failure_ ? describe(*failure_) : "whole"; }
    /// What the window held after each file.
    [[nodiscard]] const std::vector<std::uint64_t>& held() const noexcept { return held_; }
    /// Everything that the window has read, by the names of the files.
    [[nodiscard]] const std::map<std::string, std::string>& texts() const noexcept { return texts_; }
    [[nodiscard]] std::vector<const things_piece*> things() const {
        std::vector<const things_piece*> found;
        found.reserve(things_.size());
        for (const auto& piece : things_)
            found.push_back(piece.get());
        return found;
    }

  private:
    template <typename Content> bool keep(folder_answer<held_piece<Content>>&& answer, held_piece<Content>& place) {
        if (const auto* failure = std::get_if<folder_failure>(&answer)) {
            failure_ = *failure;
            return false;
        }
        place = std::get<held_piece<Content>>(std::move(answer));
        held_.push_back(budget_.used());
        return true;
    }
    void add_text(const folder_file& name, const folder_bytes& file) {
        texts_.emplace(folder_path(name).value_or(""), file.text());
    }

    folder_budget aside_{no_limit};
    folder_budget budget_;
    held_piece<opened_folder> map_;
    std::vector<held_piece<region_page>> regions_;
    std::vector<held_piece<reach_page>> reach_;
    std::vector<held_piece<things_piece>> things_;
    std::vector<held_piece<ground_piece>> ground_;
    std::map<std::string, std::string> texts_;
    std::vector<std::uint64_t> held_;
    std::optional<folder_failure> failure_;
};

enum class map_room : std::uint8_t { shared, aside };

std::unique_ptr<whole_window> window_over(folder_library& library, std::uint64_t limit = no_limit,
                                          map_room room = map_room::shared) {
    auto window = std::make_unique<whole_window>(limit);
    if (room == map_room::shared)
        window->open(library);
    else
        window->open_aside(library);
    window->read(library.squares());
    window->finish();
    return window;
}

std::map<std::string, std::string> files_of(const map_copy& copy) {
    std::map<std::string, std::string> files;
    for (const auto& entry : std::filesystem::recursive_directory_iterator(copy.folder.path))
        if (entry.is_regular_file()) {
            const auto name = entry.path().lexically_relative(copy.folder.path).generic_string();
            files.emplace(name, copy.read(name));
        }
    return files;
}

/// The steps of a save that turns the files of one revision into those of the next, in the order of the format.
class stopped_save {
  public:
    struct revisions {
        const std::map<std::string, std::string>& before;
        const std::map<std::string, std::string>& after;
    };
    explicit stopped_save(const revisions& both) {
        const auto& [before, after] = both;
        std::vector<step> pieces, pages;
        const auto changed = [&](const std::string& name, const std::string& text) {
            const auto old = before.find(name);
            return old == before.end() || old->second != text;
        };
        for (const auto& [name, text] : after) {
            if (!changed(name, text))
                continue;
            const auto staged =
                name + "." + hex_text(khaoz::worlddata::sha256(std::as_bytes(std::span(text)))) + ".new";
            steps_.push_back({staged, text, {}});
            if (name == "world.jsonl")
                start_ = {name, {}, staged};
            else
                (name.starts_with("pages/") ? pages : pieces).push_back({name, {}, staged});
        }
        steps_.push_back(start_);
        counts_ = steps_.size();
        steps_.insert(steps_.end(), pieces.begin(), pieces.end());
        steps_.insert(steps_.end(), pages.begin(), pages.end());
    }

    [[nodiscard]] std::size_t steps() const noexcept { return steps_.size(); }
    /// How many steps there are until the save counts.
    [[nodiscard]] std::size_t counts() const noexcept { return counts_; }
    void run(const map_copy& copy, std::size_t count) const {
        for (const auto& [name, text, from] : std::span(steps_).first(count))
            if (from.empty())
                copy.write({name, text});
            else
                std::filesystem::rename(copy.path(from), copy.path(name));
    }

  private:
    /// A file that is written, or one that takes the name of another.
    struct step {
        std::string name;
        std::string text;
        std::string from;
    };
    std::vector<step> steps_;
    step start_;
    std::size_t counts_ = 0;
};

/// The yard with an edit in two squares of two regions.
void edit_yard(const map_copy& copy) {
    copy.edit("pieces/s_0_-1.things.jsonl", {"\"tower\"", "\"spire\""});
    copy.edit("pieces/s_-1_-1.things.jsonl", {R"("scale":1)", R"("scale":2)"});
}

/// Something that a file says, without a file.
struct word {
    std::string text;
    [[nodiscard]] std::uint64_t retained_bytes() const noexcept { return text.size(); }
};

} // namespace

TEST_SUITE_BEGIN("map_folder_library");

TEST_CASE("opening a folder without models names the missing models") {
    constexpr std::string_view directory = "fixtures/map/format-10/yard";
    folder_library library(std::string(directory), {});
    folder_budget budget;
    const auto direct = opened_folder::open(directory, {}, budget.left());
    const auto shared = library.open(budget);
    for (const auto* failure : {std::get_if<folder_failure>(&direct), std::get_if<folder_failure>(&shared)}) {
        REQUIRE(failure != nullptr);
        CHECK(failure->fault == folder_fault::missing_target);
        CHECK(failure->file == folder_file{folder_kind::models});
    }
    CHECK(budget.used() == 0);
}

TEST_CASE("windows of one folder share every file, and the last one lets it go") {
    for (const auto& name : public_maps()) {
        CAPTURE(name);
        folder_library library("fixtures/map/format-10/" + name, models_of(name));
        auto first = window_over(library);
        REQUIRE_MESSAGE(!first->failure(), first->words());
        const auto alone = library.squares().counts();
        CHECK(alone.pieces > 0);
        CHECK(alone.pieces == alone.read);
        CHECK(alone.read_twice == 0);

        const auto second = window_over(library);
        REQUIRE_MESSAGE(!second->failure(), second->words());
        CHECK(&second->map() == &first->map());
        CHECK(second->things() == first->things());
        CHECK(second->texts() == first->texts());
        CHECK(second->budget().used() == first->budget().used());
        CHECK(second->budget().peak() == first->budget().peak());
        CHECK(library.squares().counts() == alone);

        first.reset();
        CHECK(library.squares().counts() == alone);
    }
}

TEST_CASE("a store keeps nothing when its last window is gone") {
    const map_copy copy("yard");
    std::optional<folder_library> library(std::in_place, copy.place(), models_of("yard"));
    auto window = window_over(*library);
    REQUIRE_FALSE(window->failure());
    window.reset();
    CHECK(library->squares().counts().pieces == 0);
    CHECK(library->squares().counts().bytes == 0);

    // A product may live longer than the library.
    window = window_over(*library);
    const auto texts = files_of(copy);
    library.reset();
    for (const auto& [name, text] : window->texts())
        CHECK(text == texts.at(name));
}

TEST_CASE("a window opens with the same room alone and beside others") {
    // The opening of a map needs more room than its files, so the files have a round of their own.
    for (const auto room : {map_room::shared, map_room::aside}) {
        CAPTURE(static_cast<int>(room));
        folder_library busy("fixtures/map/format-10/yard", models_of("yard"));
        const auto neighbour = window_over(busy, no_limit, room);
        REQUIRE_FALSE(neighbour->failure());
        const auto need = neighbour->budget().peak();
        std::vector<std::uint64_t> limits{0, 1, need - 1, need, need + 1};
        for (std::uint64_t part = 1; part < 48; ++part)
            limits.push_back(need * part / 48);
        // Here the next file alone is longer than the room that is left.
        for (const auto held : neighbour->held())
            if (held + 1 < need)
                limits.push_back(held + 1);
        std::size_t opened = 0;
        std::set<std::string> answers;
        for (const auto limit : limits) {
            CAPTURE(limit);
            folder_library quiet("fixtures/map/format-10/yard", models_of("yard"));
            const auto alone = window_over(quiet, limit, room), beside = window_over(busy, limit, room);
            CHECK(beside->words() == alone->words());
            CHECK(beside->budget().used() == alone->budget().used());
            CHECK(beside->texts() == alone->texts());
            CHECK(alone->failure().has_value() == (limit < need));
            opened += alone->failure() ? 0 : 1;
            answers.insert(alone->words());
        }
        CHECK(opened == 2);
        CHECK(answers.size() > (room == map_room::shared ? 1 : 6));
    }
}

TEST_CASE("a save that stops anywhere leaves every window whole in its own map or stale") {
    const map_copy old("yard"), edited("yard");
    edit_yard(edited);
    const auto before = files_of(old), after = files_of(edited);
    const stopped_save save({before, after});
    REQUIRE(save.steps() > save.counts());
    const auto is_whole = [](const whole_window& window, const std::map<std::string, std::string>& files) {
        REQUIRE(window.texts().size() > 8);
        return std::ranges::all_of(window.texts(),
                                   [&](const auto& file) { return files.at(file.first) == file.second; });
    };
    for (std::size_t done = 0; done <= save.steps(); ++done) {
        CAPTURE(done);
        const map_copy copy("yard");
        folder_library library(copy.place(), models_of("yard"));
        // One window has read everything before the save, and one has only begun.
        const auto finished = window_over(library);
        REQUIRE_FALSE(finished->failure());
        whole_window lonely, begun;
        folder_library other(copy.place(), models_of("yard"));
        lonely.open(other);
        begun.open(library);
        save.run(copy, done);

        for (auto* window : {&lonely, &begun}) {
            window->read(window == &begun ? library.squares() : other.squares());
            window->finish();
            if (done < save.counts()) {
                REQUIRE_MESSAGE(!window->failure(), window->words());
                CHECK(is_whole(*window, before));
            } else {
                REQUIRE(window->failure().has_value());
                CHECK(window->failure().value_or(folder_failure{}).fault == folder_fault::newer_revision);
            }
        }
        CHECK(is_whole(*finished, before));

        const auto next = window_over(library);
        REQUIRE_MESSAGE(!next->failure(), next->words());
        CHECK(is_whole(*next, done < save.counts() ? before : after));
        CHECK((&next->map() == &finished->map()) == (done < save.counts()));
    }
}

TEST_CASE("after a save only the files that it changed are read again") {
    const map_copy copy("yard");
    folder_library library(copy.place(), models_of("yard"));
    const auto first = window_over(library);
    REQUIRE_FALSE(first->failure());
    const auto read = library.squares().counts().read;
    const auto before = files_of(copy);
    edit_yard(copy);
    std::uint64_t changed = 0;
    for (const auto& [name, text] : files_of(copy))
        changed += text != before.at(name) && name != "world.jsonl" ? 1 : 0;
    REQUIRE(changed == 4);

    const auto second = window_over(library);
    REQUIRE_MESSAGE(!second->failure(), second->words());
    CHECK(library.squares().counts().read == read + changed);
    CHECK(first->texts() != second->texts());
}

TEST_CASE("a page that is wrong about a file is refused beside a window that holds the file") {
    const map_copy copy("yard");
    folder_library library(copy.place(), models_of("yard"));
    const auto first = window_over(library);
    REQUIRE_FALSE(first->failure());

    SUBCASE("another length") {
        const auto text = copy.read("pieces/s_0_-1.ground.jsonl");
        const auto right = reference(text), length = std::to_string(text.size());
        const auto wrong = right.substr(0, right.size() - length.size() - 1) + std::to_string(text.size() + 1) + "]";
        copy.edit("pages/r_0_-1.region.jsonl", {right, wrong});
        CHECK(window_over(library)->failure().value_or(folder_failure{}).fault == folder_fault::wrong_length);
    }
    SUBCASE("settings that give its rows no form") {
        const auto line = canonical_line(copy.read("map.json"));
        const auto prefabs = canonical_object(line).at("prefabs");
        copy.save("map.json", indented_form(changed(line, {",\"prefabs\":" + std::string(prefabs), ""})));
        CHECK(window_over(library)->failure().value_or(folder_failure{}).fault == folder_fault::malformed);
    }
    CHECK_FALSE(window_over(library)->texts() == first->texts());
}

TEST_CASE("a damaged file is read again by the next window") {
    const map_copy copy("yard");
    folder_library library(copy.place(), models_of("yard"));
    const std::string name("pieces/s_0_-1.things.jsonl"), text = copy.read(name);
    copy.write({name, "{}"});
    const auto damaged = window_over(library);
    CHECK(damaged->failure().value_or(folder_failure{}).fault == folder_fault::wrong_length);
    copy.write({name, text});
    CHECK_FALSE(window_over(library)->failure().has_value());
}

TEST_CASE("a map whose pages were made with other models opens for no window") {
    const map_copy copy("yard");
    folder_library library(copy.place(), models_of("yard"));
    const auto first = window_over(library);
    REQUIRE_FALSE(first->failure());
    const auto page = copy.read("pages/models.jsonl");
    const std::string boxes(canonical_items(split(page, '\n').at(1)).at(2));
    copy.edit("pages/models.jsonl", {boxes, "\"" + std::string(32, '0') + "\""});
    const auto next = window_over(library);
    CHECK(next->failure().value_or(folder_failure{}).fault == folder_fault::models_changed);
    CHECK(next->budget().used() == 0);
}

TEST_CASE("a map that is open is not read again while its start page stands") {
    const map_copy copy("yard");
    folder_library library(copy.place(), models_of("yard"));
    const auto first = window_over(library);
    REQUIRE_FALSE(first->failure());
    // Only an opening reads this page.
    copy.write({"pages/models.jsonl", "{}"});
    const auto second = window_over(library);
    REQUIRE_MESSAGE(!second->failure(), second->words());
    CHECK(&second->map() == &first->map());
    folder_library other(copy.place(), models_of("yard"));
    CHECK(window_over(other)->failure().value_or(folder_failure{}).fault == folder_fault::wrong_length);
}

TEST_CASE("of two windows that read one file at once the second takes the piece of the first") {
    const shared_pieces pieces;
    const piece_key key{{folder_kind::things, {1, 2}}, file_ref{{}, 4}, {}};
    folder_budget outer, inner;
    std::optional<held_piece<word>> first;
    const auto made = [](folder_budget& own) {
        REQUIRE(own.charge(4));
        return word{"once"};
    };
    // The second window comes and goes through the whole reading while the first one is still in the middle of it.
    auto second = pieces.take<word>(key, outer, [&](folder_budget& own) {
        first.emplace(pieces.take<word>(key, inner, made));
        return made(own);
    });
    CHECK(second.get() == (first ? first->get() : nullptr));
    CHECK(outer.used() == inner.used());
    CHECK(pieces.counts().pieces == 1);
    CHECK(pieces.counts().bytes == inner.used());
    CHECK(pieces.counts().read == 2);
    CHECK(pieces.counts().read_twice == 1);
    first.reset();
    CHECK(pieces.counts().pieces == 1);
    second = {};
    CHECK(pieces.counts().pieces == 0);
    CHECK(pieces.counts().bytes == 0);
    CHECK(outer.used() + inner.used() == 0);
}

TEST_CASE("windows on many threads share one map and leave nothing") {
    constexpr int threads = 4, rounds = 6;
    folder_library library("fixtures/map/format-10/yard", models_of("yard"));
    const auto expected = window_over(library)->texts();
    std::barrier start(threads);
    std::vector<int> wrong(threads, 0);
    {
        std::vector<std::jthread> all;
        all.reserve(threads);
        for (int at = 0; at < threads; ++at)
            all.emplace_back([&, at] {
                for (int round = 0; round < rounds; ++round) {
                    start.arrive_and_wait();
                    const auto window = window_over(library);
                    wrong[static_cast<std::size_t>(at)] += window->failure() || window->texts() != expected ? 1 : 0;
                }
            });
    }
    CHECK(wrong == std::vector<int>(threads, 0));
    CHECK(library.squares().counts().pieces == 0);
    CHECK(library.squares().counts().bytes == 0);
}

TEST_SUITE_END();
