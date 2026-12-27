#include "json_reader.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <cstring>
#include <new>
#include <string>
#include <system_error>
#include <vector>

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

// yyjson takes its memory from operator new, so a failed allocation is told apart and a test can count it.
void* tree_allocate(void*, std::size_t size) noexcept { return ::operator new(size, std::nothrow); }

void tree_release(void*, void* memory) noexcept { ::operator delete(memory); }

void* tree_reallocate(void*, void* memory, std::size_t old_size, std::size_t size) noexcept {
    void* grown = ::operator new(size, std::nothrow);
    if (grown != nullptr) {
        std::memcpy(grown, memory, std::min(old_size, size));
        ::operator delete(memory);
    }
    return grown;
}

constexpr yyjson_alc tree_memory{tree_allocate, tree_reallocate, tree_release, nullptr};

} // namespace

struct text_marks {
    struct mark {
        const char* start;
        text_fault fault;
        std::string_view raw;
    };

    // In-situ yyjson strings start at their original byte offsets, even when two spans have identical text.
    void neutralize(std::string_view source, const token_reader& tokens) {
        if (invalid.empty()) {
            buffer.assign(source);
            buffer.append(YYJSON_PADDING_SIZE, '\0');
        }
        const auto raw = tokens.text();
        auto* start = buffer.data() + (raw.data() - source.data());
        std::fill_n(start, raw.size(), '_');
        invalid.push_back({start, tokens.fault(), raw});
    }

    [[nodiscard]] const mark* lookup(const char* start) const noexcept {
        const auto it = std::ranges::lower_bound(invalid, start, {}, &mark::start);
        return it != invalid.end() && it->start == start ? &*it : nullptr;
    }

    std::string buffer;
    std::vector<mark> invalid;
};

node::node(const yyjson_val* value, const text_marks* marks) noexcept : value_(value), marks_(marks) {}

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

lookup_result node::find(std::string_view key, duplicate_policy duplicates, name_matching matching) const {
    const yyjson_val* found = nullptr;
    auto members = yyjson_obj_iter_with(value_);
    while (auto* name = yyjson_obj_iter_next(&members)) {
        const auto spelling = node(name, marks_).string();
        const bool matches = matching == name_matching::exact
                                 ? spelling == key
                                 : std::ranges::equal(spelling, key, std::ranges::equal_to{}, ascii_lower, ascii_lower);
        if (!matches)
            continue;
        if (found != nullptr && duplicates == duplicate_policy::refuse)
            return {lookup_status::duplicate, node(nullptr, marks_)};
        found = yyjson_obj_iter_get_val(name);
    }
    return {found == nullptr ? lookup_status::missing : lookup_status::found, node(found, marks_)};
}

void node::for_each_member(const std::function<void(std::string_view, node)>& visit) const {
    for_each_member_node([&](node name, node child) { visit(name.string(), child); });
}

void node::for_each_member_node(const std::function<void(node, node)>& visit) const {
    auto members = yyjson_obj_iter_with(value_);
    while (auto* name = yyjson_obj_iter_next(&members))
        visit(node(name, marks_), node(yyjson_obj_iter_get_val(name), marks_));
}

void node::for_each_element(const std::function<void(std::size_t, node)>& visit) const {
    auto elements = yyjson_arr_iter_with(value_);
    std::size_t index = 0;
    while (auto* element = yyjson_arr_iter_next(&elements))
        visit(index++, node(element, marks_));
}

node node::at(std::size_t index) const noexcept { return node(yyjson_arr_get(value_, index), marks_); }

std::size_t node::size() const noexcept { return yyjson_arr_size(value_) + yyjson_obj_size(value_); }

text_fault node::fault() const noexcept {
    const auto* text = yyjson_get_str(value_);
    const auto* mark = marks_ && text ? marks_->lookup(text) : nullptr;
    return mark ? mark->fault : text_fault::none;
}

std::string_view node::faulty_raw_text() const noexcept {
    const auto* text = yyjson_get_str(value_);
    const auto* mark = marks_ && text ? marks_->lookup(text) : nullptr;
    return mark ? mark->raw : std::string_view{};
}

std::string_view node::string() const {
    if (fault() != text_fault::none)
        throw invalid_text{};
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

void reader::doc_deleter::operator()(yyjson_doc* document) const noexcept { yyjson_doc_free(document); }

bool reader::read(std::string_view text, const std::function<void(const fp::FpScope&, node)>& visit,
                  read_options options) {
    const fp::FpScope document_fp;
    text_marks marks;
    // yyjson accepts comments before colons and Unicode line separators inside single-line comments.
    try {
        token_reader tokens(text, options);
        for (auto kind = tokens.read(); kind != token::end; kind = tokens.read()) {
            if ((kind == token::string || kind == token::name) && tokens.fault() != text_fault::none)
                marks.neutralize(text, tokens);
        }
    } catch (const read_error&) {
        return false;
    }
    auto flags = YYJSON_READ_NUMBER_AS_RAW;
    if (!options.strict)
        flags |= YYJSON_READ_ALLOW_COMMENTS | YYJSON_READ_ALLOW_TRAILING_COMMAS;
    // Without the in-situ flag yyjson only reads the buffer.
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-const-cast)
    char* bytes = marks.invalid.empty() ? const_cast<char*>(text.data()) : marks.buffer.data();
    if (!marks.invalid.empty())
        flags |= YYJSON_READ_INSITU;
    yyjson_read_err error{};
    reader decoded;
    decoded.document_.reset(yyjson_read_opts(bytes, text.size(), flags, &tree_memory, &error));
    if (!decoded.document_) {
        if (error.code == YYJSON_READ_ERROR_MEMORY_ALLOCATION)
            throw std::bad_alloc{};
        return false;
    }
    visit(document_fp, node(yyjson_doc_get_root(decoded.document_.get()), marks.invalid.empty() ? nullptr : &marks));
    return true;
}

number_status parse_number(const fp::FpScope& scope, std::string_view text, float& value) noexcept {
    return parse_float(scope, text, value);
}
number_status parse_number(const fp::FpScope& scope, std::string_view text, double& value) noexcept {
    return parse_float(scope, text, value);
}

} // namespace khaoz::worlddata::json
