#include "json_writer.hpp"

#include "common/fp_scope.hpp"

#include "dotnet_number_text.hpp"
#include "js_escape.hpp"

#include <array>
#include <charconv>
#include <cmath>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::json {
namespace {

template <typename Integer> auto integer_text(std::array<char, 21>& buffer, Integer value) {
    const auto end = std::to_chars(buffer.data(), buffer.data() + buffer.size(), value).ptr;
    return std::string_view(buffer.data(), static_cast<std::size_t>(end - buffer.data()));
}

} // namespace

writer::writer(const fp::FpScope& document_fp, writer_options options) noexcept
    : document_fp_(document_fp), options_(options) {}

void writer::begin_object() { begin_scope(scope_kind::object, '{'); }
void writer::end_object() { end_scope(scope_kind::object, '}'); }
void writer::begin_array() { begin_scope(scope_kind::array, '['); }
void writer::end_array() { end_scope(scope_kind::array, ']'); }

void writer::begin_scope(scope_kind kind, char open) {
    before_value();
    text_.push_back(open);
    scopes_.push_back(scope{kind});
}

void writer::end_scope(scope_kind kind, char close) {
    if (scopes_.empty() || scopes_.back().kind != kind || scopes_.back().waiting_for_value) {
        throw std::logic_error("The JSON container cannot close");
    }
    const bool has_items = scopes_.back().has_items;
    scopes_.pop_back();
    if (has_items) {
        indent();
    }
    text_.push_back(close);
}

void writer::before_value() {
    drain();
    if (scopes_.empty()) {
        if (has_root_) {
            throw std::logic_error("The JSON document already has a root value");
        }
        has_root_ = true;
        return;
    }
    auto& frame = scopes_.back();
    if (frame.kind == scope_kind::array) {
        begin_item(frame);
        return;
    }
    if (!frame.waiting_for_value) {
        throw std::logic_error("A JSON object value needs a property name");
    }
    frame.waiting_for_value = false;
}

void writer::begin_item(scope& frame) {
    if (frame.has_items) {
        text_.push_back(',');
    }
    indent();
    frame.has_items = true;
}

void writer::indent() {
    if (options_.indented) {
        text_ += options_.newline == line_ending::lf ? "\n" : "\r\n";
        text_.append(scopes_.size() * 2, ' ');
    }
}

void writer::quoted(std::string_view text) {
    text_.push_back('"');
    append_escaped(text_, text);
    text_.push_back('"');
}

void writer::name(std::string_view key) {
    drain();
    if (scopes_.empty() || scopes_.back().kind != scope_kind::object || scopes_.back().waiting_for_value) {
        throw std::logic_error("The JSON writer cannot accept a property name here");
    }
    auto& frame = scopes_.back();
    begin_item(frame);
    quoted(key);
    text_ += options_.indented ? ": " : ":";
    frame.waiting_for_value = true;
}

void writer::literal(std::string_view text) {
    before_value();
    text_.append(text);
}

void writer::value(std::string_view input) {
    before_value();
    quoted(input);
}

void writer::base64_value(byte_span bytes, base64_form form) {
    before_value();
    text_.push_back('"');
    if (form == base64_form::string)
        append_base64_escaped_plus(text_, bytes);
    else
        append_base64(text_, bytes);
    text_.push_back('"');
}

void writer::value(const char* input) {
    if (input == nullptr) {
        value(nullptr);
    } else {
        value(std::string_view(input));
    }
}

void writer::value(std::nullptr_t) { literal("null"); }
void writer::value(bool input) { literal(input ? "true" : "false"); }

void writer::value(std::int32_t number) { value(static_cast<std::int64_t>(number)); }
void writer::value(std::uint32_t number) { value(static_cast<std::uint64_t>(number)); }

void writer::value(std::int64_t number) {
    std::array<char, 21> buffer{};
    literal(integer_text(buffer, number));
}

void writer::value(std::uint64_t number) {
    std::array<char, 21> buffer{};
    literal(integer_text(buffer, number));
}

template <typename Float> void writer::floating(Float number) {
    if (!std::isfinite(number)) {
        throw std::invalid_argument("A JSON number must be finite");
    }
    before_value();
    append_number(document_fp_, text_, number);
}

void writer::value(float number) { floating(number); }
void writer::value(double number) { floating(number); }

std::string writer::write(writer_options options, const std::function<void(writer&)>& body) {
    const fp::FpScope document_fp;
    writer output(document_fp, options);
    body(output);
    output.require_complete();
    return std::move(output.text_);
}

void writer::write_to(writer_options options, const std::function<void(writer&)>& body,
                      const std::function<void(std::string_view)>& sink) {
    const fp::FpScope document_fp;
    writer output(document_fp, options);
    output.sink_ = &sink;
    body(output);
    output.require_complete();
    if (!output.text_.empty())
        sink(output.text_);
}

void writer::drain() {
    constexpr std::size_t chunk = 8192;
    if (sink_ && text_.size() >= chunk) {
        (*sink_)(text_);
        emitted_bytes_ += text_.size();
        text_.clear();
    }
}

void writer::require_complete() const {
    if (!has_root_ || !scopes_.empty())
        throw std::logic_error("The JSON document is incomplete");
}

} // namespace khaoz::worlddata::json
