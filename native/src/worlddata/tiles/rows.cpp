#include "rows.hpp"

#include <stdexcept>

namespace khaoz::worlddata::tiles {
namespace {

template <row_slot Slot>
constexpr khaoz_tiles_block_kind kind_of_rows =
    std::same_as<Slot, khaoz_tiles_object_slot> ? KHAOZ_TILES_BLOCK_OBJECTS : KHAOZ_TILES_BLOCK_MARKERS;

/// The length of a text or a tag, which the value of a null one would hide.
std::uint32_t text_length(std::u16string_view text) {
    if (text.size() >= KHAOZ_TILES_NO_TEXT)
        throw std::length_error("A text is too long");
    return static_cast<std::uint32_t>(text.size());
}

} // namespace

std::uint32_t tag_run::size() const noexcept { return units_.size() < 2 ? 0 : run_number(units_); }

tag_run::iterator tag_run::begin() const noexcept { return size() == 0 ? end() : iterator(units_.data() + 2, size()); }

tag_run::iterator tag_run::end() const noexcept { return iterator(units_.data() + units_.size(), 0); }

tag_run::iterator::value_type tag_run::iterator::operator*() const noexcept {
    const auto length = run_number({at_, 2});
    if (length == KHAOZ_TILES_NO_TEXT)
        return std::nullopt;
    return std::u16string_view(at_ + 2, length);
}

tag_run::iterator& tag_run::iterator::operator++() noexcept {
    const auto length = run_number({at_, 2});
    at_ += 2 + (length == KHAOZ_TILES_NO_TEXT ? 0 : std::size_t{length});
    --left_;
    return *this;
}

template <row_slot Slot>
row_list<Slot>::row_list(const native_block& block)
    : share_(block.share()), count_(block.count()), text_units_(block.text_units()) {
    if (block.kind() != kind_of_rows<Slot>)
        throw std::invalid_argument("A list of rows needs a block of its own kind");
}

template <row_slot Slot>
std::optional<std::u16string_view> row_list<Slot>::text(khaoz_tiles_text_place place) const noexcept {
    if (place.length == KHAOZ_TILES_NO_TEXT)
        return std::nullopt;
    const void* behind = end();
    return std::u16string_view(static_cast<const char16_t*>(behind) + place.offset, place.length);
}

template <row_slot Slot> std::optional<tag_run> row_list<Slot>::tags(khaoz_tiles_text_place place) const noexcept {
    const auto run = text(place);
    return run ? std::optional<tag_run>(std::in_place, *run) : std::nullopt;
}

std::uint32_t text_hash(std::u16string_view units) noexcept {
    std::uint32_t hash = 2166136261U;
    for (const char16_t unit : units)
        hash = (hash ^ static_cast<std::uint32_t>(unit)) * 16777619U;
    return hash;
}

template <row_slot Slot> khaoz_tiles_text_place row_builder<Slot>::place(std::optional<std::u16string_view> text) {
    if (!text)
        return {0, KHAOZ_TILES_NO_TEXT};
    const auto start = texts_.size();
    append(*text);
    return keep(start);
}

template <row_slot Slot>
khaoz_tiles_text_place row_builder<Slot>::place_tags(std::span<const std::optional<std::u16string_view>> tags) {
    const auto start = texts_.size();
    append_number(block_count(tags.size()));
    for (const auto& tag : tags) {
        append_number(tag ? text_length(*tag) : KHAOZ_TILES_NO_TEXT);
        if (tag)
            append(*tag);
    }
    return keep(start);
}

template <row_slot Slot> row_list<Slot> row_builder<Slot>::finish() && {
    if (rows_.empty())
        return {};
    const native_block block(sent_rows{kind_of_rows<Slot>, rows_.data(), block_count(rows_.size()), texts_});
    return row_list<Slot>(block);
}

template <row_slot Slot> void row_builder<Slot>::append(std::u16string_view units) {
    static_cast<void>(text_length(units));
    static_cast<void>(block_count(texts_.size() + units.size()));
    texts_.append(units);
}

template <row_slot Slot> void row_builder<Slot>::append_number(std::uint32_t number) {
    texts_.push_back(static_cast<char16_t>(number & 0xFFFFU));
    texts_.push_back(static_cast<char16_t>(number >> 16U));
}

template <row_slot Slot> khaoz_tiles_text_place row_builder<Slot>::keep(std::size_t start) {
    const auto made = std::u16string_view(texts_).substr(start);
    const auto hash = text_hash(made);
    for (auto [candidate, last] = places_.equal_range(hash); candidate != last; ++candidate) {
        const auto place = candidate->second;
        if (std::u16string_view(texts_).substr(place.offset, place.length) == made) {
            texts_.resize(start);
            return place;
        }
    }
    const khaoz_tiles_text_place place{block_count(start), text_length(made)};
    places_.emplace(hash, place);
    return place;
}

template class row_list<khaoz_tiles_object_slot>;
template class row_list<khaoz_tiles_marker_slot>;
template class row_builder<khaoz_tiles_object_slot>;
template class row_builder<khaoz_tiles_marker_slot>;

} // namespace khaoz::worlddata::tiles
