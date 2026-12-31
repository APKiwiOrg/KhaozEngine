#pragma once

#include <doctest/doctest.h>

#include <filesystem>
#include <random>
#include <string>
#include <system_error>

namespace map_trace {

namespace fs = std::filesystem;

// The test makes and removes folders past MAX_PATH, which Windows allows only behind the \\?\ prefix.
inline fs::path long_path(const fs::path& path) {
#ifdef _WIN32
    return fs::path(L"\\\\?\\" + fs::absolute(path).wstring());
#else
    return path;
#endif
}

class scratch_folder {
  public:
    scratch_folder() : path(fs::temp_directory_path() / name()), cleanup_(long_path(path)) {
        REQUIRE(fs::create_directory(path));
    }

    ~scratch_folder() {
        std::error_code error;
        fs::remove_all(cleanup_, error);
    }

    const fs::path path;

  private:
    /// Every name has the same length, because an open map keeps it and tests compare the bytes that maps hold.
    static std::string name() {
        const auto number = std::to_string(std::random_device{}());
        return "khaoz-map-pages-" + std::string(10 - number.size(), '0') + number;
    }

    const fs::path cleanup_;
};

} // namespace map_trace
