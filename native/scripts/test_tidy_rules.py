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
SOURCE = """#include <algorithm>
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


class TidyRules(unittest.TestCase):
    def test_a_size_that_msvc_refuses_is_found_and_a_cast_is_left_alone(self):
        with tempfile.TemporaryDirectory() as folder:
            source = Path(folder, "sizes.cpp")
            source.write_text(SOURCE, encoding="utf-8")
            sdk = ["-isysroot", subprocess.check_output(["xcrun", "--show-sdk-path"], text=True).strip()] if sys.platform == "darwin" else []
            result = subprocess.run(["sh", str(NATIVE / "scripts/clang-tidy.sh"), str(source), "--", "-std=c++20", *sdk],
                                    capture_output=True, text=True, env=os.environ)
        rows = SOURCE.splitlines()
        found = re.findall(r":(\d+):\d+: error: .*\[custom-size-into-fewer-bits\b", result.stdout)
        self.assertEqual([row for row in rows if row.endswith("refused")], [rows[int(line) - 1] for line in found],
                         result.stdout + result.stderr)
        self.assertNotIn("clang-diagnostic-error", result.stdout)
        self.assertNotEqual(0, result.returncode)


if __name__ == "__main__":
    unittest.main()
