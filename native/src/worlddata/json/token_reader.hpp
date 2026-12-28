#pragma once

#include <bitset>
#include <cstddef>
#include <cstdint>
#include <exception>
#include <string_view>

namespace khaoz::worlddata::json {

struct read_error final : std::exception {};

inline constexpr std::size_t default_json_depth = 64;

struct read_options {
    bool strict = false;
    std::size_t max_depth = default_json_depth;
};

enum class text_fault : std::uint8_t { none, utf8, surrogate };

enum class token : std::uint8_t {
    none,
    start_object,
    end_object,
    start_array,
    end_array,
    name,
    string,
    number,
    null,
    boolean,
    end
};

// Utf8JsonReader defers string decoding until a caller consumes the token.
class token_reader {
  public:
    explicit token_reader(std::string_view text, read_options options = {});

    [[nodiscard]] std::string_view text() const { return value_; }
    [[nodiscard]] bool escaped() const { return escaped_; }
    [[nodiscard]] text_fault fault() const { return fault_; }
    [[nodiscard]] std::size_t depth() const { return depth_; }
    /// The byte offset where the reader stands, or where it refused the input.
    [[nodiscard]] std::size_t position() const { return pos_; }

    token read();
    /// Steps to the end of the container it has just opened, which an earlier pass over the same text has found.
    void leave(std::size_t end);

  private:
    void skip_spaces();
    void skip_trivia();
    void skip_comment();
    token value(char marker);
    token name(char marker);
    token close(char marker);
    bool literal(std::string_view word);
    void string();
    void number();

    std::string_view text_;
    read_options options_;
    std::string_view value_;
    std::size_t pos_ = 0;
    std::size_t depth_ = 0;
    std::bitset<default_json_depth> objects_;
    token last_ = token::none;
    bool escaped_ = false;
    text_fault fault_ = text_fault::none;
};

} // namespace khaoz::worlddata::json
