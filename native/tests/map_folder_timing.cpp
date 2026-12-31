// Writes a dense made-up world, or opens one and reads a window of it. One process for each step, so that the most
// memory of a process belongs to that step alone.
// usage: write FOLDER SQUARES_X SQUARES_Z OBJECTS | forget FOLDER | read FOLDER SQUARES_X SQUARES_Z ROUNDS
#define DOCTEST_CONFIG_IMPLEMENT
#include "map_dense_world.hpp"
#include "map_folder_checks.hpp"

#include "worlddata/map/folder_squares.hpp"

#include <doctest/doctest.h>

#include <chrono>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <stdexcept>
#include <string>
#include <string_view>
#include <vector>

#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>

#include <psapi.h>
#else
#include <fcntl.h>
#include <sys/resource.h>
#include <unistd.h>
#endif

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;
namespace fs = std::filesystem;
using clock_type = std::chrono::steady_clock;

double milliseconds(clock_type::time_point since) {
    return std::chrono::duration<double, std::milli>(clock_type::now() - since).count();
}

#if defined(__linux__)
/// A number from the files in which Linux describes this process.
std::uint64_t own_number(const char* file, std::string_view name) {
    std::ifstream lines(file);
    std::string word;
    std::uint64_t value = 0;
    while (lines >> word)
        if (word == name && lines >> value)
            return value;
    return 0;
}
#endif

std::uint64_t most_memory() {
#ifdef _WIN32
    PROCESS_MEMORY_COUNTERS seen{};
    return K32GetProcessMemoryInfo(GetCurrentProcess(), &seen, sizeof(seen)) != 0 ? seen.PeakWorkingSetSize : 0;
#elif defined(__linux__)
    // getrusage would begin with the memory of the process that started this one.
    return own_number("/proc/self/status", "VmHWM:") * 1024;
#else
    rusage seen{};
    getrusage(RUSAGE_SELF, &seen);
    return static_cast<std::uint64_t>(seen.ru_maxrss);
#endif
}

/// The bytes that came from the disk and not from the memory of the system, where a system tells that.
std::uint64_t disk_bytes() {
#if defined(__linux__)
    return own_number("/proc/self/io", "read_bytes:");
#else
    return 0;
#endif
}

/// Asks the system to keep nothing of a file in its memory.
bool forget(const fs::path& path) {
#ifdef _WIN32
    // Opening without the cache drops the pages that the cache has of the file.
    const auto file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING,
                                  FILE_FLAG_NO_BUFFERING, nullptr);
    return file != INVALID_HANDLE_VALUE && CloseHandle(file) != 0;
#elif defined(__APPLE__)
    static_cast<void>(path);
    return false;
#else
    const int file = ::open(path.c_str(), O_RDONLY);
    if (file < 0)
        return false;
    const bool gone = ::fdatasync(file) == 0 && ::posix_fadvise(file, 0, 0, POSIX_FADV_DONTNEED) == 0;
    ::close(file);
    return gone;
#endif
}

std::string text_of(const fs::path& path) {
    const auto name = path.u8string();
    return {name.begin(), name.end()};
}

int write_world(const fs::path& folder, const dense_size& size) {
    const auto begun = clock_type::now();
    const dense_world world(folder, size);
    std::cout << "write squares=" << size.squares_x * size.squares_z << " files=" << world.files()
              << " bytes=" << world.bytes() << " ms=" << milliseconds(begun) << " most_memory=" << most_memory()
              << '\n';
    return 0;
}

int forget_world(const fs::path& folder) {
    std::uint64_t files = 0, kept = 0;
    for (const auto& entry : fs::recursive_directory_iterator(folder))
        if (entry.is_regular_file())
            ++(forget(entry.path()) ? files : kept);
    std::cout << "forget files=" << files << " kept=" << kept << '\n';
    return 0;
}

int read_world(const fs::path& folder, const dense_size& size, int rounds) {
    // The middle of the world, so that something can stand on every side of the window.
    const square_place first{(size.squares_x - 7) / 2, (size.squares_z - 6) / 2};
    const square_window window{first, {first.x + 6, first.z + 5}};
    for (int round = 0; round < rounds; ++round) {
        auto begun = clock_type::now();
        opened map(text_of(folder));
        const auto open_ms = milliseconds(begun);
        const auto open_reads = map.map().reads();
        const auto open_bytes = map.budget.used();
        const auto open_memory = most_memory();
        begun = clock_type::now();
        folder_squares squares(map.map(), map.budget);
        const auto failure = squares.load(window);
        const auto window_ms = milliseconds(begun);
        if (failure) {
            std::cout << describe(*failure) << '\n';
            return 1;
        }
        const auto reads = map.map().reads();
        std::cout << "read round=" << round << " open_ms=" << open_ms << " open_files=" << open_reads.files
                  << " open_file_bytes=" << open_reads.bytes << " open_budget=" << open_bytes
                  << " open_most_memory=" << open_memory << " window_ms=" << window_ms
                  << " squares=" << squares.all().size() << " files=" << reads.files - open_reads.files
                  << " file_bytes=" << reads.bytes - open_reads.bytes << " budget=" << map.budget.used()
                  << " budget_peak=" << map.budget.peak() << " most_memory=" << most_memory()
                  << " disk_bytes=" << disk_bytes() << '\n';
    }
    return 0;
}

} // namespace

int main(int count, char** values) {
    doctest::Context context;
    context.setAsDefaultForAssertsOutOfTestCases();
    const std::vector<std::string> words(values, values + count);
    const auto at = [&](std::size_t n) { return std::stoi(words.at(n)); };
    try {
        const auto& step = words.at(1);
        const fs::path folder(words.at(2));
        if (step == "write")
            return write_world(folder, {at(3), at(4), at(5)});
        if (step == "forget")
            return forget_world(folder);
        if (step == "read")
            return read_world(folder, {at(3), at(4), 0}, at(5));
        std::cout << "write, forget or read\n";
    } catch (const std::runtime_error& failure) {
        std::cout << failure.what() << '\n';
    } catch (const std::out_of_range&) {
        std::cout << "a word is missing\n";
    }
    return 2;
}
