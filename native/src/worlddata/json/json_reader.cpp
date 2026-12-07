#include "json_reader.hpp"

#include "common/fp_scope.hpp"

#include <system_error>

#include <fast_float/fast_float.h>
#include <yyjson.h>

namespace khaoz::worlddata::json {
namespace {

template <typename Float> bool parse_float(const fp::FpScope&, std::string_view text, Float& value) noexcept {
    if (text.empty()) {
        return false;
    }

    Float parsed{};
    const char* begin = text.data();
    const char* end = begin + text.size();
    const auto result = fast_float::from_chars(begin, end, parsed, fast_float::chars_format::json);
    if (result.ec != std::errc{} || result.ptr != end) {
        return false;
    }
    value = parsed;
    return true;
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

node node::find(std::string_view key) const noexcept {
    return node(yyjson_obj_getn(value_, key.empty() ? "" : key.data(), key.size()));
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
    const reader decoded(text);
    if (!decoded.document_) {
        return false;
    }
    visit(document_fp, node(yyjson_doc_get_root(decoded.document_.get())));
    return true;
}

bool parse_number(const fp::FpScope& scope, std::string_view text, float& value) noexcept {
    return parse_float(scope, text, value);
}
bool parse_number(const fp::FpScope& scope, std::string_view text, double& value) noexcept {
    return parse_float(scope, text, value);
}

} // namespace khaoz::worlddata::json
