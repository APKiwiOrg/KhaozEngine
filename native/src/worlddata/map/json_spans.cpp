#include "json_spans.hpp"

#include "../json/token_reader.hpp"

#include <algorithm>
#include <array>
#include <limits>

namespace khaoz::worlddata::map {
namespace {

// A container is listed when a pass over it reads more bytes than this, those of listed containers inside left out.
// So the list stays below a seventh of the text, and nested containers below the size are read a few times at most.
constexpr std::size_t most_bytes_read = 64;
constexpr std::size_t step_cost = 8;

struct open_container {
    std::size_t start = 0;
    std::size_t stepped = 0;
};

} // namespace

json_spans::json_spans(json::token_reader& reader) {
    std::array<open_container, json::default_json_depth> open;
    for (auto token = reader.read(); token != json::token::end; token = reader.read()) {
        if (token == json::token::start_object || token == json::token::start_array) {
            open[reader.depth() - 1] = {reader.position() - 1, 0};
            ++containers_;
            continue;
        }
        if (token == json::token::name || token == json::token::string)
            readable_ = readable_ && reader.fault() == json::text_fault::none;
        if (token != json::token::end_object && token != json::token::end_array)
            continue;
        const auto depth = reader.depth();
        const auto end = reader.position();
        auto [start, stepped] = open[depth];
        if (end - start - stepped > most_bytes_read && end <= std::numeric_limits<std::uint32_t>::max()) {
            rows_.push_back({static_cast<std::uint32_t>(start), static_cast<std::uint32_t>(end)});
            stepped = end - start - step_cost;
        }
        if (depth != 0)
            open[depth - 1].stepped += stepped;
    }
    std::ranges::sort(rows_, {}, &span::start);
}

std::size_t json_spans::cursor::end_of(std::size_t start) noexcept {
    if (spans_ == nullptr)
        return 0;
    const auto& rows = spans_->rows_;
    auto reach = at_;
    for (std::size_t step = 1; reach < rows.size() && rows[reach].start < start; step *= 2) {
        at_ = reach + 1;
        reach += step;
    }
    const auto from = rows.begin() + static_cast<std::ptrdiff_t>(at_);
    const auto to = rows.begin() + static_cast<std::ptrdiff_t>(std::min(reach, rows.size()));
    at_ = static_cast<std::size_t>(std::ranges::lower_bound(from, to, start, {}, &span::start) - rows.begin());
    return at_ < rows.size() && rows[at_].start == start ? rows[at_].end : 0;
}

} // namespace khaoz::worlddata::map
