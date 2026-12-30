#include "map_page_trace.hpp"

#include "map_json_damage.hpp"
#include "map_page_rich.hpp"
#include "map_trace_environment.hpp"
#include "worlddata/common/sha256.hpp"
#include "worlddata/tiles/byte_codec.hpp"

#include <algorithm>
#include <array>
#include <charconv>
#include <fstream>
#include <limits>
#include <optional>
#include <sstream>
#include <utility>

namespace map_page_trace {
namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::map;

class row {
  public:
    explicit row(std::string start) : data_(std::move(start)) {}

    void number(std::int64_t value) { data_ += '|' + std::to_string(value); }

    void text(std::string_view value) {
        data_ += '|';
        constexpr std::string_view hex = "0123456789abcdef";
        for (const auto character : value) {
            const auto byte = static_cast<unsigned char>(character);
            data_.push_back(hex[byte >> 4U]);
            data_.push_back(hex[byte & 15U]);
        }
    }

    void blank() { data_ += "|-"; }

    void rect(surface_slot_rect value) {
        for (const auto coordinate : {value.min_x, value.min_z, value.max_x, value.max_z})
            number(coordinate);
    }

    void key(patch_key_view value) {
        text(value.surface_id);
        number(value.slot_x);
        number(value.slot_z);
    }

    template <typename Items, typename Write> void items(const Items& values, Write write) {
        number(static_cast<std::int64_t>(values.size()));
        for (const auto& value : values)
            write(value);
    }

    std::string take() { return std::move(data_); }

  private:
    std::string data_;
};

std::string answer(const surface_result<decoded_directory_page>& result) {
    if (const auto* error = std::get_if<refusal>(&result))
        return failure(*error);
    row value("D");
    value.items(std::get<decoded_directory_page>(result), [&](const auto& page) {
        value.rect(page.covers);
        value.text(page.sha256);
        value.number(page.entry_count);
    });
    return value.take();
}

std::string answer(const surface_result<decoded_index_page>& result) {
    if (const auto* error = std::get_if<refusal>(&result))
        return failure(*error);
    row value("I");
    value.items(std::get<decoded_index_page>(result), [&](const auto& entry) {
        value.key(entry.key.view());
        value.rect(entry.cells);
        value.number(entry.min_height_units);
        value.number(entry.max_height_units);
        value.text(entry.payload_sha256);
        value.text(entry.semantic_sha256);
        value.items(entry.dependencies, [&](const auto& key) { value.key(key.view()); });
        value.items(entry.record_ids, [&](const auto& id) { value.text(id); });
        value.items(entry.incident_records, [&](const auto& record) {
            value.text(record.id);
            value.key(record.anchor.view());
        });
        value.items(entry.space_ids, [&](const auto& id) { value.text(id); });
        value.number(entry.loaded);
    });
    return value.take();
}

void replace(std::string& text, std::string_view from, std::string_view to) {
    for (auto start = text.find(from); start != std::string::npos; start = text.find(from, start + to.size()))
        text.replace(start, from.size(), to);
}

std::string wide_page(std::string_view source, bool directory, int count) {
    const auto begin = source.find(directory ? "\"pages\":[" : "\"entries\":[") + (directory ? 9 : 11);
    const std::string seed(source.substr(begin, source.size() - begin - 2));
    std::string result(source.substr(0, begin));
    replace(result, "\"maxXExclusive\":2,\"maxZExclusive\":2", "\"maxXExclusive\":256,\"maxZExclusive\":1");
    for (int slot = 0; slot < count; ++slot) {
        if (slot != 0)
            result += ',';
        std::string item = seed;
        const int min = directory ? slot : slot * 64;
        replace(item, "\"minX\":0,\"minZ\":0,\"maxXExclusive\":1",
                "\"minX\":" + std::to_string(min) + ",\"minZ\":0,\"maxXExclusive\":" + std::to_string(min + 1));
        if (!directory)
            replace(item, "\"slotX\":\"0\",\"slotZ\":\"0\"",
                    "\"slotX\":\"" + std::to_string(slot) + "\",\"slotZ\":\"0\"");
        result += item;
    }
    return result + "]}";
}

std::array<std::string, 5> columns(const std::string& line) {
    std::array<std::string, 5> values;
    std::size_t begin = 0;
    for (auto& value : values) {
        const auto end = line.find('\t', begin);
        value = line.substr(begin, end - begin);
        begin = end + 1;
    }
    return values;
}

std::string expand(std::string text, std::uint32_t value, std::string_view surface) {
    if (text == "@EMPTY@")
        return {};
    if (text == "@OVERSIZE@")
        return std::string(max_surface_page_bytes + 1, ' ');
    if (text.find("@METADATA@") != std::string::npos) {
        std::string metadata = "[0";
        for (std::size_t i = 0; i < max_surface_page_bytes / 24; ++i)
            metadata += ",0";
        replace(text, "@METADATA@", metadata + ']');
    }
    replace(text, "@S@", surface);
    replace(text, "@Y@", std::to_string(value % 100'001U));
    replace(text, "@H@", name(value).substr(56));
    replace(text, "@BOM@", "\xef\xbb\xbf");
    replace(text, "@BADUTF8@", "\xc0\xaf");
    return text;
}

std::string group(std::string_view tag, int count, const std::string& cases, std::string_view first) {
    return std::string(tag) + '\t' + std::to_string(count) + '\t' + hash(cases) + '\t' +
           std::string(first.substr(0, 1024)) + '\n';
}

/// Pages from the rich generator, valid or damaged. KE_MAP_PAGES_ROWS names a folder for the rows of each group.
std::string rich_group(const std::string& tag, std::uint32_t& seed, bool directory, bool damaged) {
    constexpr int count = 10'000;
    std::string cases;
    std::string first;
    for (int i = 0; i < count; ++i) {
        seed = map_trace::next(seed);
        const auto page = rich_page(seed, directory, damaged);
        const auto result =
            directory ? answer(decode_surface_directory(page.bytes, {page.surface, page.covers, name(0)}))
                      : answer(decode_surface_index(page.bytes, {page.covers, name(0), page.entries}, page.surface));
        if (i == 0)
            first = result;
        cases += result + '\n';
    }
    if (const auto folder = map_trace::environment("KE_MAP_PAGES_ROWS"))
        std::ofstream(*folder + '/' + tag + ".rows", std::ios::binary) << cases;
    return group(tag, count, cases, first);
}

/// What a manifest of these pages answers: its refusal, or the pages that cover each asked range.
std::string manifest_answer(std::vector<directory_page_ref> pages, std::span<const std::string_view> surfaces,
                            random& prng, int questions, std::optional<surface_slot_rect> full = {}) {
    std::vector<surface_slot_rect> rects;
    rects.reserve(pages.size());
    for (const auto& page : pages)
        rects.push_back(page.covers);
    const auto made = surface_storage_index::make(std::move(pages), surfaces);
    const auto* index = std::get_if<surface_storage_index>(&made);
    if (!index)
        return failure(std::get<refusal>(made));
    row result("ok");
    if (full) {
        const auto problem = index->covering(surfaces.front(), *full, nullptr, [&](const auto& page) {
            result.text(std::string_view(page.sha256).substr(56));
            return std::optional<refusal>{};
        });
        if (problem)
            return failure(*problem);
    }
    for (int q = 0; q < questions; ++q) {
        const auto around = rects[prng.next() % rects.size()];
        const auto surface = surfaces[prng.next() % surfaces.size()];
        surface_page_budget budget(static_cast<std::int32_t>(prng.next() % 64U));
        result.number(static_cast<std::uint8_t>(index->status_of({surface, around.min_x, around.min_z})));
        const auto problem = index->covering(surface, around, &budget, [&](const auto& page) {
            if (auto limit = budget.before_visit())
                return limit;
            result.text(std::string_view(page.sha256).substr(56));
            return budget.before_range();
        });
        result.text(problem ? failure(*problem) : "ok");
        result.number(budget.metadata());
        result.number(budget.visits());
        result.number(budget.ranges());
    }
    return result.take();
}

constexpr std::array<std::string_view, 2> both_surfaces{"\xee\x80\x80", "\xf0\x90\x80\x80"};

/// Small manifests whose pages touch, repeat and overlap, up to the ends of int64.
std::string overlap_groups(random& prng) {
    constexpr auto lowest = std::numeric_limits<std::int64_t>::min();
    constexpr auto highest = std::numeric_limits<std::int64_t>::max();
    constexpr std::array<std::int64_t, 11> edges{lowest, lowest + 1, -3, -2, -1, 0, 1, 2, 3, highest - 1, highest};
    const auto side = [&] {
        const auto from = prng.next() % (edges.size() - 1);
        const auto wide = prng.next() % 4U == 0;
        const auto to = from + 1 + (wide ? prng.next() % (edges.size() - 1 - from) : 0);
        return std::pair{edges[from], edges[to]};
    };
    std::string results;
    for (int set = 0; set < 10; ++set) {
        std::string cases;
        std::string first;
        for (int manifest = 0; manifest < 200; ++manifest) {
            std::vector<directory_page_ref> pages;
            const auto count = 2 + prng.next() % 7U;
            for (std::uint32_t i = 0; i < count; ++i) {
                const auto surface = std::string(both_surfaces[prng.next() % 2U]);
                const auto [min_x, max_x] = side();
                const auto [min_z, max_z] = side();
                pages.push_back({surface, {min_x, min_z, max_x, max_z}, name(i)});
            }
            const auto line = manifest_answer(std::move(pages), both_surfaces, prng, 2);
            if (manifest == 0)
                first = line;
            cases += line + '\n';
        }
        results += group("overlap-" + std::to_string(set), 200, cases, first);
    }
    return results;
}

/// Hundreds of pages with few distinct X coordinates, so that ties decide the tree.
std::string crowded_groups(random& prng) {
    std::string results;
    for (int set = 0; set < 4; ++set) {
        std::vector<directory_page_ref> pages;
        const auto count = 200 + 200 * static_cast<std::uint32_t>(set) + prng.next() % 100U;
        for (std::uint32_t i = 0; i < count; ++i) {
            const auto x = static_cast<std::int64_t>(i % 4U) * 2;
            const auto z = static_cast<std::int64_t>(i / 4U);
            pages.push_back({std::string(both_surfaces[i % 2U]), {x, z, x + 2, z + 1}, name(i)});
        }
        for (auto i = pages.size() - 1; i != 0; --i)
            std::swap(pages[i], pages[prng.next() % (i + 1)]);
        const auto line = manifest_answer(std::move(pages), both_surfaces, prng, 500);
        results += group("crowded-" + std::to_string(set), 500, line, line);
    }
    return results;
}

/// X coordinates in an order made against the managed sort, so that it reaches its heap sort.
std::string killer_groups(random& prng) {
    std::ifstream input("fixtures/map/page-killer.tsv", std::ios::binary);
    std::string results;
    std::string line;
    for (int set = 0; std::getline(input, line); ++set) {
        std::vector<directory_page_ref> pages;
        std::stringstream values(line);
        std::int64_t end_x = 0;
        for (std::int64_t x = 0; values >> x;) {
            const auto row_index = static_cast<std::int64_t>(pages.size());
            end_x = std::max(end_x, x + 1);
            pages.push_back({std::string(both_surfaces[0]),
                             {x, row_index, x + 1, row_index + 1},
                             name(static_cast<std::uint32_t>(row_index))});
        }
        const surface_slot_rect full{0, 0, end_x, static_cast<std::int64_t>(pages.size())};
        const auto answered = manifest_answer(std::move(pages), both_surfaces, prng, 500, full);
        results += group("killer-" + std::to_string(set), 501, answered, answered);
    }
    return results;
}

// Residency belongs to the verified surface and range.
std::string shared_page_group() {
    const surface_slot_rect covers{0, 0, 2, 2};
    surface_index_entry entry{};
    entry.key = {std::string(both_surfaces[0]), 0, 0};
    const auto made = surface_storage_index::make(
        {{std::string(both_surfaces[0]), covers, name(1)}, {std::string(both_surfaces[1]), covers, name(2)}},
        both_surfaces,
        {{name(1), std::string(both_surfaces[0]), covers, {{covers, name(3), 1}}},
         {name(2), std::string(both_surfaces[1]), covers, {{covers, name(3), 1}}}},
        {{name(3), std::string(both_surfaces[0]), covers, {entry}}});
    const auto& index = std::get<surface_storage_index>(made);
    row result("S");
    result.number(static_cast<std::uint8_t>(index.status_of({both_surfaces[1], 0, 0})));
    result.number(static_cast<std::uint8_t>(index.status_of({both_surfaces[0], 1, 1})));
    result.number(static_cast<std::uint8_t>(index.status_of({both_surfaces[1], 1, 1})));
    const auto line = result.take();
    return group("shared-index-page", 1, line, line);
}

std::string rich_groups() {
    std::uint32_t seed = 0x5a17c9e3U;
    std::string results = rich_group("directory-valid", seed, true, false);
    results += rich_group("index-valid", seed, false, false);
    for (int i = 0; i < 8; ++i)
        results += rich_group("directory-damaged-" + std::to_string(i), seed, true, true);
    for (int i = 0; i < 2; ++i)
        results += rich_group("index-damaged-" + std::to_string(i), seed, false, true);
    return results;
}

} // namespace

std::uint32_t random::next() noexcept { return state = map_trace::next(state); }

std::string hash(std::string_view bytes) { return tiles::digest_hex(sha256(std::as_bytes(std::span(bytes)))); }

std::string name(std::uint32_t value) {
    std::string digest(64, '0');
    std::array<char, 8> buffer{};
    const auto* end = std::to_chars(buffer.data(), buffer.data() + buffer.size(), value, 16).ptr;
    const auto length = static_cast<std::size_t>(end - buffer.data());
    digest.replace(digest.size() - length, length, buffer.data(), length);
    return digest;
}

std::string failure(const refusal& value) {
    row data("E");
    data.number(static_cast<std::uint16_t>(value.reason));
#define FIELD(name, action)                                                                                            \
    if (value.has(refusal_field::name))                                                                                \
        data.action(value.name());                                                                                     \
    else                                                                                                               \
        data.blank()
#define TEXT(name)                                                                                                     \
    if (value.has(refusal_field::name))                                                                                \
        data.text(value.name().view());                                                                                \
    else                                                                                                               \
        data.blank()
    TEXT(field_path);
    TEXT(surface_id);
    TEXT(actual_hash);
    TEXT(expected_hash);
    TEXT(subject_kind);
    TEXT(budget);
    TEXT(actual_text);
    FIELD(actual_count, number);
    FIELD(expected_count, number);
    FIELD(actual_byte_count, number);
    FIELD(expected_byte_count, number);
    FIELD(actual_integer, number);
    FIELD(minimum_integer, number);
    FIELD(maximum_integer, number);
    FIELD(limit, number);
    FIELD(index, number);
    FIELD(other_index, number);
    if (value.has(refusal_field::patch)) {
        const auto& key = value.patch();
        data.key({key.surface_id.view(), key.slot_x, key.slot_z});
    } else {
        data.blank();
    }
#undef TEXT
#undef FIELD
    return data.take();
}

std::string page_groups() {
    std::ifstream input("fixtures/map/pages-recipes.tsv", std::ios::binary);
    std::string results;
    std::string line;
    std::getline(input, line);
    std::string directory_template;
    std::string index_template;
    random prng;
    while (std::getline(input, line)) {
        auto [tag, kind, count_text, expected, source] = columns(line);
        if (tag == "directory")
            directory_template = source;
        if (tag == "index")
            index_template = source;
        const bool directory = kind == "d";
        if (source.starts_with("@WIDE"))
            source = wide_page(directory ? directory_template : index_template, directory,
                               source == "@WIDE256@" ? 256 : 257);
        const auto count = std::stoi(count_text);
        std::string cases;
        std::string first;
        for (int i = 0; i < count; ++i) {
            const auto seed = prng.next();
            const std::string surface = "s" + std::to_string(seed % 8192U);
            const surface_slot_rect rect = expected == "wide"         ? surface_slot_rect{0, 0, 256, 1}
                                           : expected == "empty-rect" ? surface_slot_rect{0, 0, 0, 2}
                                                                      : surface_slot_rect{0, 0, 2, 2};
            const auto entries = expected == "two" ? 2 : expected == "zero" ? 0 : expected == "wide" ? 256 : 1;
            const auto bytes = expand(source, seed, surface);
            const auto result = directory ? answer(decode_surface_directory(bytes, {surface, rect, name(0)}))
                                          : answer(decode_surface_index(bytes, {rect, name(0), entries}, surface));
            if (i == 0)
                first = result;
            cases += result + '\n';
        }
        results += group(tag, count, cases, first);
    }
    return results + rich_groups();
}

std::string question_groups() {
    random prng;
    std::string results;
    constexpr std::array<std::string_view, 2> surfaces{"\xee\x80\x80", "\xf0\x90\x80\x80"};
    for (int set = 0; set < 100; ++set) {
        std::vector<directory_page_ref> dirs;
        std::vector<resident_surface_directory> read_dirs;
        std::vector<resident_surface_index> read_indexes;
        for (std::uint32_t slot = 0; slot < 64; ++slot) {
            const auto state = prng.next();
            const auto id = (slot * 29 + 17) % 64;
            const auto x = static_cast<std::int64_t>(id % 8) * 2 - 8;
            const auto z = static_cast<std::int64_t>(id / 8) * 2 - 8;
            const surface_slot_rect rect{x, z, x + 2, z + 2};
            const auto surface = std::string(surfaces[(state >> 3U) & 1U]);
            const auto digest = name(id);
            const auto index_digest = name(id + 64);
            dirs.push_back({surface, rect, digest});
            if (state % 5U == 0)
                continue;
            read_dirs.push_back({digest, surface, rect, {{rect, index_digest, 1}}});
            if (state % 5U == 1)
                continue;
            surface_index_entry entry{};
            entry.key = {surface, x, z};
            entry.loaded = state % 5U == 2;
            read_indexes.push_back({index_digest, surface, rect, {entry}});
        }
        const auto index =
            surface_storage_index::make(std::move(dirs), surfaces, std::move(read_dirs), std::move(read_indexes));
        const auto* state = std::get_if<surface_storage_index>(&index);
        if (!state)
            return failure(std::get<refusal>(index));
        std::string cases;
        std::string first;
        for (int q = 0; q < 1000; ++q) {
            const auto bits = prng.next();
            const auto x = static_cast<std::int64_t>(bits % 20U) - 10;
            const auto z = static_cast<std::int64_t>((bits >> 8U) % 20U) - 10;
            const auto width = ((bits >> 16U) & 7U) + 1;
            const auto depth = ((bits >> 20U) & 7U) + 1;
            const auto surface = q % 11 == 0 ? std::string_view("unknown") : surfaces[(bits >> 24U) & 1U];
            row result("Q");
            result.number(static_cast<std::uint8_t>(state->status_of({surface, x, z})));
            surface_page_budget budget(static_cast<std::int32_t>((bits >> 26U) & 7U));
            const auto problem = state->covering(surface, {x, z, x + width, z + depth}, &budget, [&](const auto& page) {
                if (auto limit = budget.before_visit())
                    return limit;
                result.text(std::string_view(page.sha256).substr(60));
                return budget.before_range();
            });
            result.text(problem ? failure(*problem) : "ok");
            result.number(budget.metadata());
            result.number(budget.visits());
            result.number(budget.ranges());
            const auto line = result.take();
            if (q == (set * 7) % 1000)
                first = line;
            cases += line + '\n';
        }
        results += group("lookup-" + std::to_string(set), 1000, cases, first);
    }
    results += overlap_groups(prng);
    results += crowded_groups(prng);
    results += killer_groups(prng);
    results += shared_page_group();
    return results;
}

} // namespace map_page_trace
