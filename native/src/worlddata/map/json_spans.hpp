#pragma once

#include <cstddef>
#include <cstdint>
#include <vector>

namespace khaoz::worlddata::json {
class token_reader;
}

namespace khaoz::worlddata::map {

/// Where the larger containers of a text end, so that a later pass steps over them instead of reading them again.
class json_spans {
  public:
    json_spans() = default;
    /// Reads the text of a new reader to its end. A fault leaves the reader where it stands.
    explicit json_spans(json::token_reader& reader);

    /// The lookups of one pass, whose places only grow.
    class cursor {
      public:
        explicit cursor(const json_spans* spans) noexcept : spans_(spans) {}
        /// The place behind the container that starts here, or zero for one that has to be read.
        [[nodiscard]] std::size_t end_of(std::size_t start) noexcept;

      private:
        const json_spans* spans_;
        std::size_t at_ = 0;
    };

    [[nodiscard]] std::size_t size() const noexcept { return rows_.size(); }
    /// The objects and lists of the whole text.
    [[nodiscard]] std::size_t containers() const noexcept { return containers_; }
    /// Whether C# can read every name and string of the text.
    [[nodiscard]] bool readable() const noexcept { return readable_; }

  private:
    struct span {
        std::uint32_t start;
        std::uint32_t end;
    };

    std::vector<span> rows_;
    std::size_t containers_ = 0;
    bool readable_ = true;
};

} // namespace khaoz::worlddata::map
