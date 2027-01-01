#pragma once

#include "folder_check_facts.hpp"
#include "folder_check_links.hpp"
#include "folder_page_set.hpp"
#include "map_expansion_input.hpp"
#include "open_map.hpp"

#include <memory>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map::check {

/// How much text the finished files have, which bounds what a map with this content takes in memory.
struct text_sizes {
    explicit text_sizes(std::span<const written_file> files) noexcept;

    std::uint64_t all = 0;
    std::uint64_t commas = 0;
    std::uint64_t largest = 0;
    /// Everything that is no ground, no plants and no page.
    std::uint64_t rows = 0;

    /// The most that the tiles, the patches and the root of the map take in the types of format 9.
    [[nodiscard]] std::uint64_t typed() const noexcept { return 2 * all + 32 * commas + fixed; }
    /// The most that the work on one file after the other takes beside them.
    [[nodiscard]] std::uint64_t reading() const noexcept { return 8 * (rows + largest) + fixed; }

    static constexpr std::uint64_t fixed = std::uint64_t{64} * 1024;
};

/// The finished files, found by the names and the hashes that a page gives.
class finished_files {
  public:
    finished_files(std::span<const written_file> files, folder_budget& budget);

    /// The text of a file that is there with this length and hash. Anything else throws folder_refused.
    [[nodiscard]] std::string_view text(const folder_file& name, const std::optional<file_ref>& expected);
    /// Refuses the first file that no page names.
    void require_all_read() const;

  private:
    struct entry {
        const written_file* file;
        bool read = false;
    };
    std::vector<entry> rows_;
};

/// A finished map that has been read again, in the blocks and tiles of format 9.
struct reopened_map {
    /// The lease of the input points into it.
    std::unique_ptr<open_map> map;
    std::shared_ptr<const map_expansion_input> input;
};

/// Reads every page and every piece from the start page on. It gives the numbers and the plant chunks as facts, and
/// where every thing stands. Without models it cannot say what those of the objects bring.
[[nodiscard]] reopened_map reopen(finished_files& files, fact_list& facts, folder_places& places,
                                  const verified_assets* models, folder_budget& budget);

/// The square that the name pages give for a thing. When things of several kinds have the name, the first of the given
/// kinds counts, and else the first one on the page.
[[nodiscard]] std::optional<square_place> square_of(std::span<const written_file> files, std::string_view id,
                                                    std::span<const std::string_view> kinds);

} // namespace khaoz::worlddata::map::check
