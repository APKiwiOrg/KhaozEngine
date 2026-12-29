#pragma once

#include <filesystem>
#include <fstream>
#include <random>
#include <stdexcept>
#include <string>
#include <string_view>

namespace khaoz::worlddata::files::test {

class temporary_folder {
  public:
    temporary_folder()
        : path(std::filesystem::temp_directory_path() / ("khaoz-files-" + std::to_string(std::random_device{}()))) {
        if (!std::filesystem::create_directory(path))
            throw std::runtime_error("Temporary folder already exists");
    }

    temporary_folder(const temporary_folder&) = delete;
    temporary_folder& operator=(const temporary_folder&) = delete;

    ~temporary_folder() {
        std::error_code ignored;
        std::filesystem::remove_all(path, ignored);
    }

    const std::filesystem::path path;
};

inline void put_file(const std::filesystem::path& path, std::string_view contents) {
    std::ofstream stream;
    stream.exceptions(std::ios::failbit | std::ios::badbit);
    stream.open(path, std::ios::binary);
    stream.write(contents.data(), static_cast<std::streamsize>(contents.size()));
    stream.close();
}

} // namespace khaoz::worlddata::files::test
