#include "map_root_grammar.hpp"

#include <algorithm>
#include <array>

namespace map_root_trace {
namespace {

constexpr std::string_view alphabet = "{}[],:\"0-e.xnt \\/*";
constexpr std::uint32_t node_ops = 6;
constexpr std::uint32_t byte_ops = 7;

std::pair<std::size_t, std::size_t> quoted_bounds(std::string_view text) noexcept {
    const auto start = text.find('"');
    const auto end = start == std::string_view::npos ? start : text.find('"', start + 1);
    if (end == std::string_view::npos)
        return {0, 0};
    return {start + 1, end};
}

// A piece with an escape stays, since no JSON writes its letter large.
std::string recased(std::string text) {
    const auto [start, end] = quoted_bounds(text);
    if (std::string_view(text).substr(start, end - start).find('\\') != std::string_view::npos)
        return text;
    for (auto at = start; at < end; ++at)
        if (text[at] >= 'a' && text[at] <= 'z')
            text[at] = static_cast<char>(text[at] - ('a' - 'A'));
    return text;
}

std::string escaped(std::string text) {
    const auto [start, end] = quoted_bounds(text);
    if (start >= end)
        return text;
    const auto letter = static_cast<unsigned char>(text[start]);
    if (!((letter >= 'a' && letter <= 'z') || (letter >= 'A' && letter <= 'Z')))
        return text;
    constexpr std::string_view hex = "0123456789abcdef";
    const std::array<char, 6> code{'\\', 'u', '0', '0', hex[letter >> 4U], hex[letter & 15U]};
    return text.replace(start, 1, std::string_view(code.data(), code.size()));
}

std::string damaged_node(std::string text, std::uint32_t op, const std::string& junk) {
    switch (op) {
    case 0:
        return {};
    case 1:
        return text + ',' + text;
    case 2: {
        const auto colon = text.find("\":");
        return !text.empty() && text.front() == '"' && colon != std::string::npos ? text.substr(0, colon + 2) + junk
                                                                                  : junk;
    }
    case 3:
        return recased(std::move(text));
    case 4:
        return escaped(std::move(text));
    default:
        return text + ',' + recased(text);
    }
}

std::string comment_after_comma(std::string text, std::uint32_t pick) {
    const auto commas = static_cast<std::uint32_t>(std::ranges::count(text, ','));
    if (commas == 0)
        return text;
    auto wanted = pick % commas;
    for (std::size_t at = 0; at < text.size(); ++at)
        if (text[at] == ',' && wanted-- == 0)
            return text.insert(at + 1, "/*c*/");
    return text;
}

struct byte_damage {
    std::uint32_t operation;
    std::uint32_t position;
    std::uint32_t replacement;
};

std::string damaged_bytes(std::string text, const byte_damage& change) {
    if (text.empty())
        return text;
    const auto at = static_cast<std::size_t>(change.position % static_cast<std::uint32_t>(text.size()));
    const char letter = alphabet[change.replacement % alphabet.size()];
    switch (change.operation) {
    case 6:
        return text.erase(at, 1);
    case 7:
        text[at] = letter;
        return text;
    case 8:
        return text.insert(at, 1, letter);
    case 9:
        return text.substr(0, at);
    case 10:
        return text.insert(at, "\xc0\xaf");
    case 11:
        return text.insert(at, "\\ud800");
    default:
        return text.insert(at, "/*c*/");
    }
}

} // namespace

grammar::grammar(const std::vector<std::string>& lines) {
    for (const auto& line : lines) {
        if (line.empty() || line.front() == '#')
            continue;
        const auto split = line.find(" =");
        rules_[line.substr(0, split)].push_back(line.size() > split + 3 ? line.substr(split + 3) : std::string());
    }
}

std::uint32_t grammar::next() noexcept {
    state_ ^= state_ << 13U;
    state_ ^= state_ >> 17U;
    state_ ^= state_ << 5U;
    return state_;
}

std::size_t grammar::expand(std::string_view rule) {
    const auto& alternatives = rules_.find(rule)->second;
    const std::string_view text = alternatives[next() % alternatives.size()];
    const auto index = nodes_.size();
    nodes_.emplace_back();
    targets_.push_back(index);
    std::size_t from = 0;
    while (from < text.size()) {
        const auto open = std::min(text.find('<', from), text.size());
        if (open > from)
            nodes_[index].parts.push_back({text.substr(from, open - from)});
        if (open == text.size())
            break;
        const auto close = text.find('>', open);
        const auto inner = text.substr(open + 1, close - open - 1);
        from = close + 1;
        const auto child = inner.front() == '{'  ? members(inner.substr(1, inner.size() - 2))
                           : inner.back() == '*' ? repeated(inner.substr(0, inner.size() - 1))
                                                 : expand(inner);
        nodes_[index].parts.push_back({{}, child, true});
    }
    return index;
}

std::size_t grammar::repeated(std::string_view rule) {
    const auto index = nodes_.size();
    nodes_.push_back({join::list, {}, {}});
    const auto count = next() % 4;
    for (std::uint32_t i = 0; i < count; ++i) {
        const auto child = expand(rule);
        nodes_[index].parts.push_back({{}, child, true});
    }
    return index;
}

std::size_t grammar::members(std::string_view names) {
    const auto index = nodes_.size();
    nodes_.push_back({join::object, {}, {}});
    while (!names.empty()) {
        const auto space = std::min(names.find(' '), names.size());
        const auto child = expand(names.substr(0, space));
        nodes_[index].parts.push_back({{}, child, true});
        names.remove_prefix(std::min(space + 1, names.size()));
    }
    if (next() % 2 == 0) {
        auto& parts = nodes_[index].parts;
        for (auto i = parts.size(); i-- > 1;)
            std::swap(parts[i], parts[next() % (i + 1)]);
    }
    return index;
}

std::string grammar::render(std::size_t index) const {
    const auto& made = nodes_[index];
    std::string text;
    if (made.how == join::object)
        text += '{';
    bool first = true;
    for (const auto& part : made.parts) {
        const auto piece = part.is_node ? render(part.node) : std::string(part.literal);
        if (made.how != join::sequence) {
            if (piece.empty())
                continue;
            if (!first)
                text += ',';
            first = false;
        }
        text += piece;
    }
    if (made.how == join::object)
        text += '}';
    for (const auto& [op, junk] : made.damage)
        text = damaged_node(std::move(text), op, junk);
    return text;
}

grammar_case grammar::make(std::uint32_t index, std::string_view form, bool damaged) {
    state_ = 0x924fd613U ^ (index * 0x9e3779b9U);
    if (state_ == 0)
        state_ = 1;
    nodes_.clear();
    targets_.clear();
    const auto root = expand(form);
    std::vector<byte_damage> bytes;
    std::string group = "valid";
    if (damaged) {
        const auto count = 1 + next() % 3;
        for (std::uint32_t i = 0; i < count; ++i) {
            const auto op = next() % (node_ops + byte_ops);
            if (i == 0)
                group = "op" + std::to_string(op);
            if (op < node_ops) {
                const auto target = targets_[next() % targets_.size()];
                auto junk = op == 2 ? render(expand("junk")) : std::string();
                nodes_[target].damage.emplace_back(op, std::move(junk));
            } else {
                const auto at = next();
                bytes.push_back({op, at, next()});
            }
        }
    } else if (next() % 4 == 0) {
        nodes_[targets_[next() % targets_.size()]].damage.emplace_back(3, std::string());
    }
    auto text = render(root);
    if (!damaged && next() % 4 == 0)
        text = comment_after_comma(std::move(text), next());
    for (const auto& change : bytes)
        text = damaged_bytes(std::move(text), change);
    return {std::move(text), std::move(group)};
}

} // namespace map_root_trace
