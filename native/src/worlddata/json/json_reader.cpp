#include "json_reader.hpp"

#include "common/fp_scope.hpp"
#include "token_reader.hpp"

#include <algorithm>
#include <system_error>

#include <fast_float/fast_float.h>
#include <yyjson.h>

namespace khaoz::worlddata::json {
namespace {

template <typename Float> number_status parse_float(const fp::FpScope&, std::string_view text, Float& value) noexcept {
    if (text.empty()) {
        return number_status::malformed;
    }

    Float parsed{};
    const char* begin = text.data();
    const char* end = begin + text.size();
    const auto result = fast_float::from_chars(begin, end, parsed, fast_float::chars_format::json);
    // fast_float writes the rounded signed zero or infinity even when it reports a range error.
    if (result.ec != std::errc{} && result.ec != std::errc::result_out_of_range)
        return number_status::malformed;
    if (result.ptr != end) {
        // System.Text.Json recognizes a number prefix only at a JSON delimiter.
        constexpr std::string_view delimiters = ",}] \n\r\t/";
        return delimiters.find(*result.ptr) != std::string_view::npos ? number_status::partial
                                                                      : number_status::malformed;
    }
    value = parsed;
    return number_status::parsed;
}

char ascii_lower(char value) noexcept {
    return value >= 'A' && value <= 'Z' ? static_cast<char>(value + ('a' - 'A')) : value;
}

} // namespace

node::node(const yyjson_val* value) noexcept : value_(value) {}

value_kind node::kind() const noexcept {
    switch (yyjson_get_type(value_)) {
    case YYJSON_TYPE_NULL:
        return value_kind::null;
    case YYJSON_TYPE_BOOL:
        return value_kind::boolean;
    case YYJSON_TYPE_RAW:
        return value_kind::number;
    case YYJSON_TYPE_STR:
        return value_kind::string;
    case YYJSON_TYPE_ARR:
        return value_kind::array;
    case YYJSON_TYPE_OBJ:
        return value_kind::object;
    default:
        return value_kind::missing;
    }
}

lookup_result node::find(std::string_view key, duplicate_policy duplicates, name_matching matching) const noexcept {
    const yyjson_val* found = nullptr;
    auto members = yyjson_obj_iter_with(value_);
    while (auto* name = yyjson_obj_iter_next(&members)) {
        const auto spelling = node(name).string();
        const bool matches = matching == name_matching::exact
                                 ? spelling == key
                                 : std::ranges::equal(spelling, key, std::ranges::equal_to{}, ascii_lower, ascii_lower);
        if (!matches)
            continue;
        if (found != nullptr && duplicates == duplicate_policy::refuse)
            return {lookup_status::duplicate, node(nullptr)};
        found = yyjson_obj_iter_get_val(name);
    }
    return {found == nullptr ? lookup_status::missing : lookup_status::found, node(found)};
}

void node::for_each_member(const std::function<void(std::string_view, node)>& visit) const {
    auto members = yyjson_obj_iter_with(value_);
    while (auto* name = yyjson_obj_iter_next(&members))
        visit(node(name).string(), node(yyjson_obj_iter_get_val(name)));
}

void node::for_each_element(const std::function<void(std::size_t, node)>& visit) const {
    auto elements = yyjson_arr_iter_with(value_);
    std::size_t index = 0;
    while (auto* element = yyjson_arr_iter_next(&elements))
        visit(index++, node(element));
}

node node::at(std::size_t index) const noexcept { return node(yyjson_arr_get(value_, index)); }

std::size_t node::size() const noexcept { return yyjson_arr_size(value_) + yyjson_obj_size(value_); }

std::string_view node::string() const noexcept {
    const auto* text = yyjson_get_str(value_);
    return text == nullptr ? std::string_view{} : std::string_view(text, yyjson_get_len(value_));
}

std::string_view node::number_text() const noexcept {
    const auto* text = yyjson_get_raw(value_);
    return text == nullptr ? std::string_view{} : std::string_view(text, yyjson_get_len(value_));
}

std::optional<bool> node::boolean() const noexcept {
    if (!yyjson_is_bool(value_)) {
        return std::nullopt;
    }
    return yyjson_get_bool(value_);
}

reader::reader(std::string_view text) noexcept
    : document_(
          yyjson_read(text.data(), text.size(),
                      YYJSON_READ_ALLOW_COMMENTS | YYJSON_READ_ALLOW_TRAILING_COMMAS | YYJSON_READ_NUMBER_AS_RAW)) {}

void reader::doc_deleter::operator()(yyjson_doc* document) const noexcept { yyjson_doc_free(document); }

bool reader::read(std::string_view text, const std::function<void(const fp::FpScope&, node)>& visit) {
    const fp::FpScope document_fp;
    // yyjson accepts comments before colons and Unicode line separators inside single-line comments.
    try {
        token_reader tokens(text);
        while (tokens.read() != token::end) {
        }
    } catch (const read_error&) {
        return false;
    }
    const reader decoded(text);
    if (!decoded.document_) {
        return false;
    }
    visit(document_fp, node(yyjson_doc_get_root(decoded.document_.get())));
    return true;
}

number_status parse_number(const fp::FpScope& scope, std::string_view text, float& value) noexcept {
    return parse_float(scope, text, value);
}
number_status parse_number(const fp::FpScope& scope, std::string_view text, double& value) noexcept {
    return parse_float(scope, text, value);
}

} // namespace khaoz::worlddata::json
