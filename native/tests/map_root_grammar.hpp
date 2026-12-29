#pragma once

#include <cstdint>
#include <map>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace map_root_trace {

struct grammar_case {
    std::string bytes;
    std::string group;
};

/// Generates the trace's roots from root-grammar.txt, byte for byte as the managed MapRootGrammar does.
class grammar {
  public:
    explicit grammar(const std::vector<std::string>& lines);

    [[nodiscard]] grammar_case make(std::uint32_t index, std::string_view form, bool damaged);

  private:
    enum class join : std::uint8_t { sequence, list, object };

    // A part is literal text or the node at an index of nodes_.
    struct part {
        std::string_view literal;
        std::size_t node = 0;
        bool is_node = false;
    };

    struct node {
        join how = join::sequence;
        std::vector<part> parts;
        std::vector<std::pair<std::uint32_t, std::string>> damage;
    };

    [[nodiscard]] std::uint32_t next() noexcept;
    std::size_t expand(std::string_view rule);
    std::size_t repeated(std::string_view rule);
    std::size_t members(std::string_view names);
    [[nodiscard]] std::string render(std::size_t index) const;

    std::map<std::string, std::vector<std::string>, std::less<>> rules_;
    std::vector<node> nodes_;
    // Rule nodes in the order they were made, the targets of damage.
    std::vector<std::size_t> targets_;
    std::uint32_t state_ = 1;
};

} // namespace map_root_trace
