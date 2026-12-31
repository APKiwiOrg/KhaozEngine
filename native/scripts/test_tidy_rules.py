"""Hold clang-tidy to our own rules in native/.clang-tidy, which an experimental switch turns on."""

import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import unittest

NATIVE = Path(__file__).resolve().parents[1]
# MSVC refuses the lines that end in "refused" and accepts the others.
SIZES = """#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <string>
constexpr std::array<char, 3> text{'a', 'b', 'c'};
struct row {
    std::uint32_t count;
};
void take(std::uint32_t count);
void take_row(row value);
void sizes(const std::string& word, bool some) {
    std::uint32_t count = text.size();  // refused
    count = word.size();  // refused
    take(text.size());  // refused
    take(text.size() + 1);  // refused
    take(2 * (text.size() + 1));  // refused
    take(some ? text.size() : 0);  // refused
    take_row(row{text.size()});  // refused
    const std::uint16_t narrow = text.size();  // refused
    const row braces{text.size()};  // refused
    const auto few = std::min<std::uint32_t>(text.size(), 4);  // refused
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


# The lines that end in "refused" end the program on Windows when memory runs out.
MEMORY = """#include <deque>
#include <exception>
#include <list>
#include <map>
#include <memory>
#include <optional>
#include <set>
#include <type_traits>
#include <unordered_map>
#include <utility>
#include <vector>
using rows = std::map<int, int>;
struct written { written() noexcept {} rows held; };  // refused
struct defaulted { defaulted() noexcept = default; std::unordered_map<int, int> held; };  // refused
struct moved { moved(moved&&) noexcept = default; std::set<int> held; };  // refused
struct outside { outside(outside&&) noexcept; std::list<int> held; };  // refused
outside::outside(outside&& other) noexcept : held(std::move(other.held)) {}  // refused
struct plain { rows held; };
struct member { member(member&&) noexcept = default; plain inner; };  // refused
struct deeper { deeper(deeper&&) noexcept = default; member inner; };  // refused
struct derived : plain { derived(derived&&) noexcept = default; };  // refused
struct paired { paired(paired&&) noexcept = default; std::pair<int, rows> held; };  // refused
struct maybe { maybe() noexcept = default; maybe(maybe&&) = default; std::optional<rows> held; };
struct maybe_moved { maybe_moved(maybe_moved&&) noexcept = default; std::optional<rows> held; };  // refused
struct silent { silent() = default; silent(silent&&) = default; silent& operator=(silent&&) noexcept = default; rows held; };
struct computed { computed(computed&&) noexcept(std::is_nothrow_move_constructible_v<rows>) = default; rows held; };
struct pointer { pointer(pointer&&) noexcept = default; std::unique_ptr<rows> held; rows* other; };
struct sequence { sequence(sequence&&) noexcept = default; std::vector<rows> held; std::deque<int> line; };
class owner {
  public:
    rows take() noexcept { return std::move(held_); }  // refused
    rows leave() { return std::move(held_); }
    const rows& look() const noexcept { return held_; }
    void replace(rows& from) noexcept { held_ = std::move(from); }
    std::vector<rows> all() noexcept { return std::move(all_); }
    int operator()(int count) noexcept { std::set<int> seen; return count + int(seen.size()); }  // refused
  private:
    rows held_;
    std::vector<rows> all_;
};
int local() noexcept { plain here; return int(here.held.size()); }  // refused
int caught() noexcept { try { rows here; return int(here.size()); } catch (const std::bad_alloc&) { return 0; } }
int within() noexcept { auto later = [] { rows here; return int(here.size()); }; return later(); }
std::optional<plain> some(plain& from) noexcept { return std::move(from); }  // refused
std::optional<plain> none() noexcept { return std::nullopt; }
auto lambda = []() noexcept { rows here; return int(here.size()); };  // refused
void uses(silent& first, rows& other) {
    silent second(std::move(first));
    first = std::move(second);
    static_cast<void>(other);
}
"""


def refused(text):
    return [row for row in text.splitlines() if row.endswith("refused")]


class TidyRules(unittest.TestCase):
    def rows(self, rule, text):
        """The rows of the text that clang-tidy names for the rule."""
        with tempfile.TemporaryDirectory() as folder:
            source = Path(folder, "source.cpp")
            source.write_text(text, encoding="utf-8")
            sdk = ["-isysroot", subprocess.check_output(["xcrun", "--show-sdk-path"], text=True).strip()] if sys.platform == "darwin" else []
            result = subprocess.run([sys.executable, "-B", str(NATIVE / "scripts/clang-tidy.py"), f"--checks=-*,{rule}", str(source),
                                     "--", "-std=c++20", *sdk], capture_output=True, text=True, env=os.environ)
        self.assertNotIn("clang-diagnostic-error", result.stdout)
        self.assertNotEqual(0, result.returncode, result.stdout + result.stderr)
        found = re.findall(rf":(\d+):\d+: (?:error|warning): .*\[{rule}\b", result.stdout)
        return [text.splitlines()[int(line) - 1] for line in found]

    def test_a_size_that_msvc_refuses_is_found_and_a_cast_is_left_alone(self):
        self.assertEqual(refused(SIZES), self.rows("custom-size-into-fewer-bits", SIZES))

    def test_a_written_noexcept_over_a_container_that_takes_memory_on_windows_is_found(self):
        self.assertEqual(refused(MEMORY), self.rows("custom-noexcept-takes-memory", MEMORY))


if __name__ == "__main__":
    unittest.main()
