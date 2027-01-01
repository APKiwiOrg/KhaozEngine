"""Hold clang-tidy to our own rules in native/.clang-tidy, which an experimental switch turns on."""

from concurrent.futures import ThreadPoolExecutor
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import unittest

NATIVE = Path(__file__).resolve().parents[1]
# MSVC refuses the rows marked size. Those marked memory end the program on Windows when memory runs out.
SOURCE = """#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <deque>
#include <exception>
#include <list>
#include <map>
#include <memory>
#include <optional>
#include <set>
#include <string>
#include <type_traits>
#include <unordered_map>
#include <utility>
#include <vector>
using rows = std::map<int, int>;
struct written { written() noexcept {} rows held; };  // memory
struct texts { texts(int count = 1'000, const char* name = "(/*", char mark = ')') noexcept; rows held; };  // memory
struct fronted { explicit(true) fronted(int count = 3) noexcept( true ); rows held; };  // memory
struct defaulted { defaulted() noexcept = default; std::unordered_map<int, int> held; };  // memory
struct moved { moved(moved&&) noexcept = default; std::set<int> held; };  // memory
struct outside { outside(outside&&) noexcept; std::list<int> held; };  // memory
outside::outside(outside&& other) noexcept : held(std::move(other.held)) {}  // memory
struct plain { rows held; };
struct member { member(member&&) noexcept = default; plain inner; };  // memory
struct deeper { deeper(deeper&&) noexcept = default; member inner; };  // memory
struct deepest { deepest(deepest&&) noexcept = default; deeper inner; };  // memory
struct derived : plain { derived(derived&&) noexcept = default; };  // memory
struct paired { paired(paired&&) noexcept = default; std::pair<int, rows> held; };  // memory
struct arrayed { arrayed(arrayed&&) noexcept = default; std::array<rows, 2> held; };  // memory
struct maybe { maybe() noexcept = default; maybe(maybe&&) = default; std::optional<rows> held; };
struct maybe_moved { maybe_moved(maybe_moved&&) noexcept = default; std::optional<rows> held; };  // memory
struct filled { filled& operator=(filled&&) noexcept = default; std::optional<rows> held; };  // memory
struct silent { silent() = default; silent(silent&&) = default; silent& operator=(silent&&) noexcept = default; rows held; };
struct computed { computed(computed&&) noexcept(std::is_nothrow_move_constructible_v<rows>) = default; rows held; };
#define MOVED(name) name(name&&) = default
struct by_macro { MOVED(by_macro); rows held; };
struct pointer { pointer(pointer&&) noexcept = default; std::unique_ptr<rows> held; rows* other; };
struct sequence { sequence(sequence&&) noexcept = default; std::vector<rows> held; std::deque<int> line; };
class owner {
  public:
    rows take() noexcept { return std::move(held_); }  // memory
    rows leave() { return std::move(held_); }
    const rows& look() const noexcept { return held_; }
    void replace(rows& from) noexcept { held_ = std::move(from); }
    std::vector<rows> all() noexcept { return std::move(all_); }
    int operator()(int count) noexcept { std::set<int> seen; return count + int(seen.size()); }  // memory
  private:
    rows held_;
    std::vector<rows> all_;
};
int local() noexcept { plain here; return int(here.held.size()); }  // memory
int caught() noexcept { try { rows here; return int(here.size()); } catch (const std::bad_alloc&) { return 0; } }
int caught_by_value() noexcept { try { rows here; return int(here.size()); } catch (std::bad_alloc) { return 0; } }
int uncaught() { try { return []() noexcept { rows here; return int(here.size()); }(); } catch (...) { return 0; } }  // memory
int within() noexcept { auto later = [] { rows here; return int(here.size()); }; return later(); }
std::optional<plain> some(plain& from) noexcept { return std::move(from); }  // memory
std::optional<plain> none() noexcept { return std::nullopt; }
int made_by_the_caller(const rows& given = {}) noexcept { return int(given.size()); }
int never_made() noexcept { decltype(rows{})* none = nullptr; return int(sizeof(rows{})) + int(noexcept(rows{})) + int(none == nullptr); }
auto lambda = []() noexcept { rows here; return int(here.size()); };  // memory
auto asked = [](int (*call)() noexcept) noexcept(std::is_nothrow_move_constructible_v<rows>) { rows here; return call() + int(here.size()); };
auto trailing = [](int count) noexcept -> int { rows here; return count + int(here.size()); };  // memory
const char* word = "äöüäöüäöüäöüäöü"; auto after_wide_text = []() noexcept { rows here; return int(here.size()); };  // memory
void uses(silent& first, rows& other) {
    silent second(std::move(first));
    first = std::move(second);
    static_cast<void>(other);
}
struct last { last() = default; rows held; };
constexpr std::array<char, 3> text{'a', 'b', 'c'};
struct row {
    std::uint32_t count;
};
void take(std::uint32_t count);
void take_row(row value);
void sizes(const std::string& word, bool some) {
    std::uint32_t count = text.size();  // size
    count = word.size();  // size
    take(text.size());  // size
    take(text.size() + 1);  // size
    take(2 * (text.size() + 1));  // size
    take(some ? text.size() : 0);  // size
    take_row(row{text.size()});  // size
    const std::uint16_t narrow = text.size();  // size
    const row braces{text.size()};  // size
    const auto few = std::min<std::uint32_t>(text.size(), 4);  // size
    take(static_cast<std::uint32_t>(text.size()));
    take(std::uint32_t(word.size()));
    const row cast{static_cast<std::uint32_t>(text.size())};
    constexpr std::size_t named = 3;
    take(named);
    take(sizeof(row));
    take(sizeof(text.front()));
    take(std::uint32_t{text.size()});
    take(text.empty() ? sizeof(int) : sizeof(short));
    __extension__ const unsigned __int128 huge = text.size();
    const auto least = std::min<std::uint64_t>(word.size() - 1, 4);
    const std::size_t wide = text.size();
    const std::int64_t length = static_cast<std::int64_t>(wide);
    static_cast<void>(narrow), static_cast<void>(braces), static_cast<void>(cast), static_cast<void>(length), static_cast<void>(least), static_cast<void>(few), static_cast<void>(huge);
}
"""
# Each source fails the lint for its rule alone.
ALONE = {
    "custom-size-into-fewer-bits": """#include <string>
unsigned length(const std::string& word) { return word.size(); }
""",
    "custom-noexcept-takes-memory": """#include "header.hpp"
"""}
HEADER = """#include <map>
struct written { written() noexcept {} std::map<int, int> held; };
"""
# clang-tidy names this class for the rule as well, and the wrapper hides it.
SILENT = """#include <map>
struct silent { silent() = default; std::map<int, int> held; };
"""
BROKEN = SILENT + """static_assert(sizeof(int) == 3, "first line\\nsecond line");
"""


def lint(text):
    """Run the lint of Product CI on the text."""
    with tempfile.TemporaryDirectory() as folder:
        source = Path(folder, "source.cpp")
        source.write_text(text, encoding="utf-8")
        Path(folder, "header.hpp").write_text(HEADER, encoding="utf-8")
        sdk = ["-isysroot", subprocess.check_output(["xcrun", "--show-sdk-path"], text=True).strip()] if sys.platform == "darwin" else []
        return subprocess.run([sys.executable, "-B", str(NATIVE / "scripts/tidy-source.py"), str(source), "--", "-std=c++20", *sdk],
                              capture_output=True, encoding="utf-8", env=os.environ)


class TidyRules(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        with ThreadPoolExecutor(3) as pool:
            cls.result, cls.silent, cls.broken, *alone = pool.map(lint, [SOURCE, SILENT, BROKEN, *ALONE.values()])
        cls.alone = dict(zip(ALONE, alone))

    def check(self, rule, mark):
        self.assertNotIn("clang-diagnostic-error", self.result.stdout)
        rows = SOURCE.splitlines()
        found = re.findall(rf":(\d+):\d+: (?:error|warning): .*\[{rule}\b", self.result.stdout)
        self.assertEqual([row for row in rows if row.endswith(mark)], [rows[int(line) - 1] for line in found])

    def test_a_size_that_msvc_refuses_is_found_and_a_cast_is_left_alone(self):
        self.check("custom-size-into-fewer-bits", "// size")

    def test_a_written_noexcept_over_a_container_that_takes_memory_on_windows_is_found(self):
        self.check("custom-noexcept-takes-memory", "// memory")

    def test_a_finding_of_one_rule_fails_the_lint_and_a_finding_that_the_wrapper_hides_does_not(self):
        for rule, result in self.alone.items():
            with self.subTest(rule):
                self.assertEqual([rule], re.findall(r": (?:error|warning): .*\[([\w-]+)", result.stdout))
                self.assertNotEqual(0, result.returncode)
        self.assertEqual((0, ""), (self.silent.returncode, self.silent.stdout))

    def test_an_error_keeps_its_text_after_a_finding_that_the_wrapper_hides(self):
        self.assertNotEqual(0, self.broken.returncode)
        self.assertIn("first line", self.broken.stdout)
        self.assertNotIn("custom-noexcept-takes-memory", self.broken.stdout)


if __name__ == "__main__":
    unittest.main()
