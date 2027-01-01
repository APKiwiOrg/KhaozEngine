#pragma once

#include "json_value.hpp"

#include "../common/sha256.hpp"

#include <cstddef>
#include <cstdint>
#include <functional>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::map {

/// written is C#'s own order, ordinal sorts the members of every object as the native root digest does.
enum class member_order : std::uint8_t { written, ordinal };

/// Writes compact JSON with the escapes and number text of System.Text.Json.
class form_writer {
  public:
    struct member {
        std::string_view name;
        std::function<void()> value;
    };

    form_writer(const fp::FpScope& document_fp, std::string& output, member_order order) noexcept
        : document_fp_(document_fp), output_(output), order_(order) {}
    /// The most that waits in the buffer for a hash. A buffer with this room never grows.
    static constexpr std::size_t hash_buffer = 16384;
    /// Feeds the text into a hash as it grows, holding only its last part in buffer.
    form_writer(const fp::FpScope& document_fp, std::string& buffer, member_order order, sha256_stream& hash) noexcept
        : document_fp_(document_fp), output_(buffer), order_(order), hash_(&hash) {}
    /// Counts the written form without retaining the complete output.
    form_writer(const fp::FpScope& document_fp, std::string& buffer, std::size_t& byte_count) noexcept
        : document_fp_(document_fp), output_(buffer), order_(member_order::written), byte_count_(&byte_count) {}
    /// Hands the rest of the text to the sink.
    void flush();

    /// Takes the members in C#'s written order. A member that C# leaves out is not passed in.
    void object(std::vector<member> members);
    /// Each value written by elements is one element.
    void array(const std::function<void()>& elements);
    void text(std::string_view utf8);
    void boolean(bool value) { literal(value ? "true" : "false"); }
    void null() { literal("null"); }
    void integer(std::int64_t value);
    void number(float value);
    void number(double value);
    /// False once a number was written that C# cannot write, so the text has no digest.
    [[nodiscard]] bool finite() const noexcept { return finite_; }
    [[nodiscard]] const fp::FpScope& scope() const noexcept { return document_fp_; }
    [[nodiscard]] bool measuring() const noexcept { return byte_count_ != nullptr; }
    void encoded_size(std::size_t bytes) {
        begin_value();
        *byte_count_ += bytes;
    }
    [[nodiscard]] member_order order() const noexcept { return order_; }
    [[nodiscard]] std::size_t depth() const noexcept { return places_.size(); }
    /// A number as the file has it.
    void number_text(std::string_view text) { literal(text); }
    /// A checked value as JsonElement.WriteTo copies it.
    void copy(const json_value& value);
    /// A canonical raw value embedded by a converter. The ordinal form sorts its members as usual.
    void encoded(std::string_view bytes);

  private:
    void begin_value();
    void mark_unwritable();
    void quoted(std::string_view utf8);
    void literal(std::string_view text) {
        begin_value();
        if (byte_count_ != nullptr) {
            *byte_count_ += text.size();
        } else if (hash_ != nullptr && text.size() >= hash_piece) {
            flush();
            hash_->append(std::as_bytes(std::span(text)));
        } else {
            output_.append(text);
        }
    }

    /// A buffer of this size goes to the sink before the next value.
    static constexpr std::size_t flush_at = hash_buffer / 2;
    /// A longer value goes into a hash without a copy, and a longer text in pieces of this size.
    static constexpr std::size_t hash_piece = 1024;
    enum class place : std::uint8_t { member, first_element, later_element };

    const fp::FpScope& document_fp_;
    std::string& output_;
    member_order order_;
    std::vector<place> places_;
    bool finite_ = true;
    sha256_stream* hash_ = nullptr;
    std::size_t* byte_count_ = nullptr;
};

} // namespace khaoz::worlddata::map
