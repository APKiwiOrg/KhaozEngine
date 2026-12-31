#pragma once

#include "map_folder_fixture.hpp"
#include "map_test_folder.hpp"

#include "worlddata/common/sha256.hpp"
#include "worlddata/map/folder_names.hpp"
#include "worlddata/map/root_surfaces.hpp"

#include <doctest/doctest.h>

#include <filesystem>
#include <fstream>
#include <span>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map::test_folder {

/// One replacement in the text of a file, which must hold the old part.
struct text_change {
    std::string_view from;
    std::string_view to;
};

inline std::string changed(std::string text, const text_change& change) {
    const auto at = text.find(change.from);
    REQUIRE(at != std::string::npos);
    return text.replace(at, change.from.size(), change.to);
}

struct new_rows {
    std::string_view list;
    std::string_view rows;
};

/// Puts rows before the first one of a list, or into the empty list.
inline std::string with_rows(std::string text, const new_rows& added) {
    const auto open = "\"" + std::string(added.list) + "\":[";
    const auto at = text.find(open);
    REQUIRE(at != std::string::npos);
    const auto end = at + open.size();
    return text.insert(end, std::string(added.rows) + (text[end] == ']' ? "" : ","));
}

/// The way in which a page names a file with this content.
inline std::string reference(std::string_view text) {
    return "[\"" + hex_text(sha256(std::as_bytes(std::span(text)))) + "\"," + std::to_string(text.size()) + "]";
}

struct file_text {
    std::string_view name;
    std::string_view text;
};

/// A public map in a folder of its own that a test may damage.
class map_copy {
  public:
    explicit map_copy(std::string_view name) {
        std::filesystem::copy(std::filesystem::path("fixtures/map/format-10") / name, folder.path,
                              std::filesystem::copy_options::recursive);
    }

    [[nodiscard]] std::string place() const {
        const auto text = folder.path.u8string();
        return {text.begin(), text.end()};
    }
    [[nodiscard]] std::filesystem::path path(std::string_view name) const { return folder.path / name; }
    [[nodiscard]] std::string read(std::string_view name) const { return read_bytes(path(name)); }
    void write(const file_text& file) const {
        std::ofstream out(path(file.name), std::ios::binary | std::ios::trunc);
        out.write(file.text.data(), static_cast<std::streamsize>(file.text.size()));
        REQUIRE(out.good());
    }
    /// Writes a file and lets every page up to the start page name it as a save would.
    void save(std::string_view name, std::string_view text) const {
        const auto before = read(name);
        write({name, text});
        const auto owner = named_by(name);
        if (!owner.empty())
            save(owner, changed(read(owner), {reference(before), reference(text)}));
    }
    void edit(std::string_view name, const text_change& change) const { save(name, changed(read(name), change)); }
    /// Shows an edited file to a check, then puts the old one back, so that a table of changes needs one copy.
    template <typename Check> void with(std::string_view name, const text_change& change, const Check& check) const {
        const auto before = read(name);
        edit(name, change);
        check();
        save(name, before);
    }

    const map_trace::scratch_folder folder;

  private:
    /// The page that names a file, or nothing for the start page.
    static std::string named_by(std::string_view name) {
        if (name == "world.jsonl")
            return {};
        if (!name.starts_with("pieces/"))
            return "world.jsonl";
        const bool plants = name[7] == 'r';
        const auto parts = split(name.substr(9, name.find('.') - 9), '_');
        const square_place at{number(parts[0]), number(parts[1])};
        return folder_path({folder_kind::region, plants ? at : region_of(at)}).value_or("");
    }
};

} // namespace khaoz::worlddata::map::test_folder
