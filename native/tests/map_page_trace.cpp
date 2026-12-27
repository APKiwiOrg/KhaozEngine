#include "map_page_trace.hpp"

#include "worlddata/common/sha256.hpp"
#include "worlddata/tiles/byte_codec.hpp"

#include <array>
#include <charconv>
#include <fstream>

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

} // namespace

std::uint32_t random::next() noexcept {
    state ^= state << 13U;
    state ^= state >> 17U;
    state ^= state << 5U;
    return state;
}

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
                                          : answer(decode_surface_index(bytes, surface, {rect, name(0), entries}));
            if (i == 0)
                first = result;
            cases += result + '\n';
        }
        results += group(tag, count, cases, first);
    }
    return results;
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
            read_dirs.push_back({digest, {{rect, index_digest, 1}}});
            if (state % 5U == 1)
                continue;
            surface_index_entry entry{};
            entry.key = {surface, x, z};
            entry.loaded = state % 5U == 2;
            read_indexes.push_back({index_digest, {entry}});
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
    return results;
}

} // namespace map_page_trace
