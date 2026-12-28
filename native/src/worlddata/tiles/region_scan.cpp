#include "region_scan.hpp"

#include "../common/ordinal_fold.hpp"
#include "../json/js_escape.hpp"
#include "../json/token_reader.hpp"

#include <algorithm>
#include <array>
#include <charconv>
#include <cstddef>
#include <cstdint>
#include <span>
#include <system_error>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

using json::read_error;
using json::token;
using json::token_reader;

struct utf8_step {
    std::size_t length;
    bool well_formed;
};

utf8_step next_utf8(std::string_view bytes) {
    const auto at = [&](std::size_t i) { return i < bytes.size() ? static_cast<unsigned char>(bytes[i]) : 0U; };
    const unsigned lead = at(0);
    if (lead < 0x80U)
        return {1, true};
    if (lead < 0xC2U || lead > 0xF4U)
        return {1, false};
    const unsigned low = lead == 0xE0U ? 0xA0U : lead == 0xF0U ? 0x90U : 0x80U;
    const unsigned high = lead == 0xEDU ? 0x9FU : lead == 0xF4U ? 0x8FU : 0xBFU;
    if (at(1) < low || at(1) > high)
        return {1, false};
    const std::size_t length = lead < 0xE0U ? 2 : lead < 0xF0U ? 3 : 4;
    for (std::size_t i = 2; i < length; ++i)
        if (at(i) < 0x80U || at(i) > 0xBFU)
            return {i, false};
    return {length, true};
}

// Encoding.UTF8.GetString, which the serializer uses for path names, turns each maximal ill-formed
// subsequence into one U+FFFD.
std::string dotnet_text(std::string_view bytes) {
    std::string text;
    text.reserve(bytes.size());
    while (!bytes.empty()) {
        const auto step = next_utf8(bytes);
        text.append(step.well_formed ? bytes.substr(0, step.length) : std::string_view("\xEF\xBF\xBD"));
        bytes.remove_prefix(step.length);
    }
    return text;
}

enum class shape : std::uint8_t { i32, i64, text, tags, planes, objects, markers };

struct member_shape {
    std::string_view key;
    shape kind;
};

constexpr std::array region_members{member_shape{"rx", shape::i32}, member_shape{"rz", shape::i32},
                                    member_shape{"planes", shape::planes}, member_shape{"objects", shape::objects},
                                    member_shape{"markers", shape::markers}};
constexpr std::array plane_members{
    member_shape{"heights", shape::text},         member_shape{"underlay", shape::text},
    member_shape{"overlay", shape::text},         member_shape{"overlayshape", shape::text},
    member_shape{"overlayrotation", shape::text}, member_shape{"settings", shape::text}};
constexpr std::array object_members{member_shape{"id", shape::i64},    member_shape{"archetypeid", shape::text},
                                    member_shape{"x", shape::i32},     member_shape{"z", shape::i32},
                                    member_shape{"plane", shape::i32}, member_shape{"rotation", shape::i32},
                                    member_shape{"tags", shape::tags}};
constexpr std::array marker_members{member_shape{"name", shape::text}, member_shape{"x", shape::i32},
                                    member_shape{"z", shape::i32}, member_shape{"plane", shape::i32},
                                    member_shape{"tags", shape::tags}};
constexpr std::array prefab_members{member_shape{"name", shape::text},      member_shape{"width", shape::i32},
                                    member_shape{"height", shape::i32},     member_shape{"planecount", shape::i32},
                                    member_shape{"planes", shape::planes},  member_shape{"objects", shape::objects},
                                    member_shape{"markers", shape::markers}};
constexpr std::array prefab_plane_members{
    member_shape{"heightsrelative", shape::text}, member_shape{"underlay", shape::text},
    member_shape{"overlay", shape::text},         member_shape{"overlayshape", shape::text},
    member_shape{"overlayrotation", shape::text}, member_shape{"settings", shape::text}};
constexpr std::array prefab_object_members{
    member_shape{"archetypeid", shape::text}, member_shape{"x", shape::i32},        member_shape{"z", shape::i32},
    member_shape{"plane", shape::i32},        member_shape{"rotation", shape::i32}, member_shape{"sizex", shape::i32},
    member_shape{"sizez", shape::i32},        member_shape{"tags", shape::tags}};

// Follows the serializer through the region DTO in token order. Mapped members convert as they are reached
// and other members are skipped unread, so the path is the one its read stack holds at the first failure.
class dto_walk {
  public:
    explicit dto_walk(std::string_view text, bool prefab) : reader_(text), prefab_(prefab) {}

    std::optional<std::string> follow() {
        try {
            const auto root = reader_.read();
            if (root != token::null)
                object(root, prefab_ ? std::span<const member_shape>(prefab_members) : region_members);
            reader_.read();
            return std::nullopt;
        } catch (const read_error&) {
            return std::move(path_);
        }
    }

  private:
    void object(token first, std::span<const member_shape> members) {
        if (first != token::start_object)
            throw read_error{};
        const auto parent = path_.size();
        while (reader_.read() != token::end_object) {
            if (reader_.fault() == json::text_fault::surrogate)
                throw read_error{};
            const auto name = reader_.escaped() ? json::unescaped(reader_.text()) : std::string(reader_.text());
            const auto shown = dotnet_text(name);
            const bool quoted = shown.find_first_of(". '/\"[]()\t\n\r\f\b\\") != std::string::npos ||
                                shown.find("\xC2\x85") != std::string::npos ||
                                shown.find("\xE2\x80\xA8") != std::string::npos ||
                                shown.find("\xE2\x80\xA9") != std::string::npos;
            path_.append(quoted ? "['" : ".").append(shown).append(quoted ? "']" : "");
            const auto key = reader_.fault() == json::text_fault::none ? folded_member_name(name) : std::string{};
            const auto member = std::ranges::find(members, std::string_view(key), &member_shape::key);
            if (member == members.end())
                skip();
            else
                value(member->kind);
            path_.resize(parent);
        }
    }

    void skip() {
        const auto outer = reader_.depth();
        do {
            reader_.read();
        } while (reader_.depth() > outer);
    }

    void value(shape kind) {
        const auto first = reader_.read();
        switch (kind) {
        case shape::i32:
            return integer<std::int32_t>(first);
        case shape::i64:
            return integer<std::int64_t>(first);
        case shape::text:
            return text(first);
        case shape::tags:
            return list(first, [&](token item) { text(item); });
        case shape::planes:
            return rows(first, prefab_ ? prefab_plane_members : plane_members);
        case shape::objects:
            return rows(first, prefab_ ? std::span<const member_shape>(prefab_object_members) : object_members);
        case shape::markers:
            return rows(first, marker_members);
        }
    }

    void rows(token first, std::span<const member_shape> members) {
        list(first, [&](token item) {
            if (item != token::null)
                object(item, members);
        });
    }

    template <class Element> void list(token first, const Element& element) {
        if (first == token::null)
            return;
        if (first != token::start_array)
            throw read_error{};
        const auto parent = path_.size();
        for (std::size_t count = 0;; ++count) {
            path_.resize(parent);
            path_.append("[").append(std::to_string(count)).append("]");
            const auto item = reader_.read();
            if (item == token::end_array)
                break;
            element(item);
        }
        path_.resize(parent);
    }

    template <class Integer> void integer(token first) const {
        if (first != token::number)
            throw read_error{};
        Integer parsed{};
        const auto digits = reader_.text();
        const auto [end, error] = std::from_chars(digits.data(), digits.data() + digits.size(), parsed);
        if (error != std::errc{} || end != digits.data() + digits.size())
            throw read_error{};
    }

    void text(token first) const {
        if (first == token::null)
            return;
        if (first != token::string || reader_.fault() != json::text_fault::none)
            throw read_error{};
    }

    token_reader reader_;
    bool prefab_;
    std::string path_ = "$";
};

} // namespace

std::optional<std::string> region_failure_path(std::string_view bytes) { return dto_walk(bytes, false).follow(); }

std::optional<std::string> prefab_failure_path(std::string_view bytes) { return dto_walk(bytes, true).follow(); }

} // namespace khaoz::worlddata::tiles
