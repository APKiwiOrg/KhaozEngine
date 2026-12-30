#include "map_session_folder.hpp"

#include "worlddata/common/sha256.hpp"
#include "worlddata/tiles/byte_codec.hpp"

#include <algorithm>
#include <span>
#include <utility>

namespace map_session {

using namespace map_trace;

std::vector<std::string> split(std::string_view text, char separator) {
    std::vector<std::string> parts;
    for (std::size_t start = 0;;) {
        const auto end = text.find(separator, start);
        parts.emplace_back(text.substr(start, end - start));
        if (end == std::string_view::npos)
            return parts;
        start = end + 1;
    }
}

std::vector<std::string> lines_of(const fs::path& path) {
    auto lines = split(bytes_of(path), '\n');
    if (!lines.empty() && lines.back().empty())
        lines.pop_back();
    return lines;
}

namespace {

std::vector<fs::path> files_of(const fs::path& folder, char kind) {
    if (kind == 'm')
        return {folder / "map.json"};
    const bool tiles = kind == 't';
    std::vector<fs::path> files;
    for (const auto& entry : fs::recursive_directory_iterator(
             tiles ? folder / "tiles" : folder / "tiles" / "surfaces" / std::string(1, kind)))
        if (entry.is_regular_file() && (!tiles || entry.path().filename().string().starts_with("t_")))
            files.push_back(entry.path());
    std::ranges::sort(files, {}, [](const fs::path& path) { return path.filename().string(); });
    return files;
}

std::string replaced(std::string text, std::string_view before, std::string_view after, bool all) {
    auto at = text.find(before);
    REQUIRE(at != std::string::npos);
    for (; at != std::string::npos; at = all ? text.find(before, at + after.size()) : std::string::npos)
        text.replace(at, before.size(), after);
    return text;
}

std::string save_beside(const fs::path& file, std::string_view text) {
    auto name = khaoz::worlddata::tiles::digest_hex(
        khaoz::worlddata::sha256(std::as_bytes(std::span(text.data(), text.size()))));
    write_bytes(file.parent_path() / (name + ".json"), text);
    return name;
}

// A changed index page gets a new name, and so do its directory page and the entry in the manifest.
void rewrite(const fs::path& folder, std::string_view before, std::string_view after, const fs::path& index) {
    const auto old = index.stem().string();
    const auto name = save_beside(index, replaced(bytes_of(index), before, after, false));
    const auto directories = files_of(folder, 'd');
    const auto directory = std::ranges::find_if(
        directories, [&](const fs::path& file) { return bytes_of(file).find(old) != std::string::npos; });
    REQUIRE(directory != directories.end());
    const auto new_directory = save_beside(*directory, replaced(bytes_of(*directory), old, name, true));
    const auto manifest = folder / "map.json";
    write_bytes(manifest, replaced(bytes_of(manifest), directory->stem().string(), new_directory, true));
    fs::remove(index);
    fs::remove(*directory);
}

} // namespace

void damage(const fs::path& folder, std::string_view damages) {
    for (const auto& text : split(damages, ' ')) {
        const auto parts = split(text, '~');
        const auto kind = parts[0][1];
        // An earlier damage can have taken a file away.
        const auto file_at = [&](std::string_view place) {
            const auto files = files_of(folder, kind);
            return files[number_of<std::size_t>(place) % files.size()];
        };
        const auto file = file_at(std::string_view(parts[0]).substr(2));
        auto bytes = bytes_of(file);
        switch (parts[0][0]) {
        case 'm':
            fs::remove(file);
            break;
        case 'b': {
            auto& byte = bytes[number_of<std::size_t>(parts[1]) % bytes.size()];
            byte = static_cast<char>(static_cast<unsigned char>(byte) ^ 1U);
            write_bytes(file, bytes);
            break;
        }
        case 't':
            write_bytes(file, std::string_view(bytes).substr(0, number_of<std::size_t>(parts[1])));
            break;
        case 's':
            write_bytes(file, bytes_of(file_at(parts[1])));
            break;
        case 'j':
            write_bytes(file, replaced(std::move(bytes), parts[1], parts[2], true));
            break;
        case 'e':
            rewrite(folder, parts[1], parts[2], file);
            break;
        default:
            FAIL("unknown damage " << text);
        }
    }
}

folder_files files_of_map(std::string_view name) {
    folder_files files;
    if (name == "dense") {
        for (const auto& line : lines_of("fixtures/map/session-folder.tsv")) {
            const auto tab = line.find('\t');
            files.emplace(line.substr(0, tab), line.substr(tab + 1));
        }
        return files;
    }
    const auto folder = fs::path("fixtures/map/maps") / name / "tiled";
    for (const auto& entry : fs::recursive_directory_iterator(folder))
        if (entry.is_regular_file())
            files.emplace(fs::relative(entry.path(), folder), bytes_of(entry.path()));
    return files;
}

void restore(const fs::path& folder, folder_files wanted) {
    fs::create_directories(folder);
    std::vector<fs::path> present;
    for (const auto& entry : fs::recursive_directory_iterator(folder))
        if (entry.is_regular_file())
            present.push_back(entry.path());
    for (const auto& file : present) {
        const auto found = wanted.find(fs::relative(file, folder));
        if (found == wanted.end())
            fs::remove(file);
        else if (bytes_of(file) == found->second)
            wanted.erase(found);
    }
    for (const auto& [name, bytes] : wanted) {
        // Windows takes no forward slash in a path with the long prefix.
        const auto path = (folder / name).make_preferred();
        fs::create_directories(path.parent_path());
        write_bytes(path, bytes);
    }
}

} // namespace map_session
