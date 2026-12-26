#pragma once

#include "../common/base64.hpp"

#include <cstddef>
#include <cstdint>
#include <functional>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::json {

enum class line_ending : std::uint8_t { lf, crlf };

struct writer_options {
    bool indented = false;
    line_ending newline = line_ending::lf;
};

class writer {
  public:
    [[nodiscard]] static std::string write(writer_options options, const std::function<void(writer&)>& body);

    writer(const writer&) = delete;
    writer& operator=(const writer&) = delete;

    void begin_object();
    void end_object();
    void begin_array();
    void end_array();
    void name(std::string_view key);
    void value(std::string_view input);
    void value(const char* input);
    void value(std::nullptr_t);
    void value(bool input);
    void value(std::int32_t number);
    void value(std::uint32_t number);
    void value(std::int64_t number);
    void value(std::uint64_t number);
    void value(float number);
    void value(double number);
    /// Bytes as System.Text.Json writes a byte array: Base64 that no escape touches. Base64 in a string has escapes.
    void base64_value(byte_span bytes);

  private:
    writer(const fp::FpScope& document_fp, writer_options options) noexcept;

    enum class scope_kind : std::uint8_t { object, array };
    struct scope {
        scope_kind kind;
        bool has_items = false;
        bool waiting_for_value = false;
    };

    void begin_scope(scope_kind kind, char open);
    void end_scope(scope_kind kind, char close);
    void before_value();
    void begin_item(scope& frame);
    void indent();
    void quoted(std::string_view text);
    void literal(std::string_view text);

    template <typename Float> void floating(Float number);

    const fp::FpScope& document_fp_;
    writer_options options_;
    std::string text_;
    std::vector<scope> scopes_;
};

} // namespace khaoz::worlddata::json
