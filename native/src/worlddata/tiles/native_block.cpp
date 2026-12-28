#include "native_block.hpp"

#include <algorithm>
#include <atomic>
#include <cstring>
#include <limits>
#include <new>
#include <span>

namespace khaoz::worlddata::tiles {
namespace {

constexpr auto relaxed = std::memory_order_relaxed;
constexpr std::size_t alignment = 16;
constexpr std::size_t most_bytes = std::numeric_limits<std::uint32_t>::max();

struct living_blocks {
    std::atomic<std::size_t> blocks{0}, bytes{0}, holders{0};
};
constinit living_blocks living;

struct block_deleter {
    std::size_t bytes;

    void operator()(void* block) const noexcept {
        living.blocks.fetch_sub(1, relaxed);
        living.bytes.fetch_sub(bytes, relaxed);
        ::operator delete(block);
    }
};

void* counted_memory(std::size_t bytes) {
    static_assert(__STDCPP_DEFAULT_NEW_ALIGNMENT__ >= alignment);
    // A block smaller than the alignment has no promise of it.
    void* memory = ::operator new(std::max(bytes, alignment));
    living.blocks.fetch_add(1, relaxed);
    living.bytes.fetch_add(bytes, relaxed);
    return memory;
}

std::size_t layer_bytes(khaoz_tiles_block_kind kind, std::uint32_t count) {
    if (kind != KHAOZ_TILES_BLOCK_BYTES && kind != KHAOZ_TILES_BLOCK_SHORTS)
        throw std::invalid_argument("A block of values holds bytes or shorts");
    const auto bytes = block_bytes(kind, count, 0);
    if (!bytes)
        throw std::length_error("A layer has too many bytes");
    return *bytes;
}

std::size_t row_bytes(const sent_rows& sent) {
    if (sent.kind != KHAOZ_TILES_BLOCK_OBJECTS && sent.kind != KHAOZ_TILES_BLOCK_MARKERS)
        throw std::invalid_argument("A block of rows holds objects or markers");
    if (sent.count == 0 || sent.rows == nullptr)
        throw std::invalid_argument("A block of rows needs a row");
    const auto bytes = block_bytes(sent.kind, sent.count, block_count(sent.texts.size()));
    if (!bytes)
        throw std::length_error("The rows and their texts have too many bytes");
    return *bytes;
}

bool is_within(khaoz_tiles_text_place place, std::size_t units) noexcept {
    if (place.length == KHAOZ_TILES_NO_TEXT)
        return place.offset == 0;
    return place.offset <= units && place.length <= units - place.offset;
}

/// Whether the tags of a run fill it, no unit less and none more.
bool is_whole_run(std::u16string_view run) {
    std::size_t at = 0;
    const auto next = [&](std::uint32_t& number) {
        if (run.size() - at < 2)
            return false;
        number = run_number(run.substr(at));
        at += 2;
        return true;
    };
    std::uint32_t tags = 0;
    if (!next(tags))
        return false;
    // Each tag takes units, so a count that lies ends with the run.
    for (; tags != 0; --tags) {
        std::uint32_t length = 0;
        if (!next(length))
            return false;
        if (length == KHAOZ_TILES_NO_TEXT)
            continue;
        if (length > run.size() - at)
            return false;
        at += length;
    }
    return at == run.size();
}

bool has_good_tags(khaoz_tiles_text_place place, std::u16string_view texts) {
    if (!is_within(place, texts.size()))
        return false;
    return place.length == KHAOZ_TILES_NO_TEXT || is_whole_run(texts.substr(place.offset, place.length));
}

khaoz_tiles_text_place text_of(const khaoz_tiles_object_slot& row) noexcept { return row.archetype; }
khaoz_tiles_text_place text_of(const khaoz_tiles_marker_slot& row) noexcept { return row.name; }

/// The rows of a block and the texts behind them.
template <class Slot> void check_rows(const void* memory, std::size_t count, std::u16string_view texts) {
    const bool good = std::ranges::all_of(std::span(static_cast<const Slot*>(memory), count), [&](const Slot& row) {
        return is_within(text_of(row), texts.size()) && has_good_tags(row.tags, texts);
    });
    if (!good)
        throw std::invalid_argument("A row points outside its texts");
}

} // namespace

block_usage measure_blocks() noexcept {
    return {living.blocks.load(relaxed), living.bytes.load(relaxed), living.holders.load(relaxed)};
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The order of the C call that asks it.
std::optional<std::size_t> block_bytes(std::uint32_t kind, std::uint32_t count, std::uint32_t text_units) noexcept {
    std::size_t each = 0;
    switch (kind) {
    case KHAOZ_TILES_BLOCK_BYTES:
        each = 1;
        break;
    case KHAOZ_TILES_BLOCK_SHORTS:
        each = 2;
        break;
    case KHAOZ_TILES_BLOCK_OBJECTS:
        each = sizeof(khaoz_tiles_object_slot);
        break;
    case KHAOZ_TILES_BLOCK_MARKERS:
        each = sizeof(khaoz_tiles_marker_slot);
        break;
    default:
        return std::nullopt;
    }
    static_assert(sizeof(std::size_t) >= 8, "Products of two 32-bit numbers have to fit");
    const auto bytes = each * count + std::size_t{2} * text_units;
    return bytes <= most_bytes ? std::optional(bytes) : std::nullopt;
}

std::uint32_t block_count(std::size_t count) {
    if (count > std::numeric_limits<std::uint32_t>::max())
        throw std::length_error("A block has too many elements");
    return static_cast<std::uint32_t>(count);
}

// A shared_ptr that cannot allocate its count runs the deleter, so nothing is left behind.
block_share::block_share(void* memory, std::size_t bytes) : memory_(memory, block_deleter{bytes}) {
    living.holders.fetch_add(1, relaxed);
}

block_share::block_share(const block_share& other) noexcept : memory_(other.memory_) {
    if (memory_)
        living.holders.fetch_add(1, relaxed);
}

block_share& block_share::operator=(const block_share& other) noexcept {
    // The copy counts the new holder and takes the old one with it.
    block_share taken(other);
    memory_.swap(taken.memory_);
    return *this;
}

block_share::~block_share() {
    if (memory_)
        living.holders.fetch_sub(1, relaxed);
}

native_block::native_block(khaoz_tiles_block_kind kind, std::uint32_t count)
    : kind_(kind), count_(count), bytes_(layer_bytes(kind, count)), memory_(counted_memory(bytes_)),
      share_(memory_, bytes_) {
    std::memset(memory_, 0, bytes_);
}

native_block::native_block(const sent_rows& sent)
    : kind_(sent.kind), count_(sent.count), bytes_(row_bytes(sent)), memory_(counted_memory(bytes_)),
      share_(memory_, bytes_) {
    text_units_ = static_cast<std::uint32_t>(sent.texts.size());
    const auto text_bytes = std::size_t{2} * text_units_;
    const auto rows_bytes = bytes_ - text_bytes;
    std::memcpy(memory_, sent.rows, rows_bytes);
    if (text_bytes != 0) {
        // Through a plain pointer, because what a caller sends may stand at any address.
        const void* texts = sent.texts.data();
        std::memcpy(static_cast<std::byte*>(memory_) + rows_bytes, texts, text_bytes);
    }
    const void* const behind = static_cast<const std::byte*>(memory_) + rows_bytes;
    const std::u16string_view copied(static_cast<const char16_t*>(behind), text_units_);
    if (kind_ == KHAOZ_TILES_BLOCK_OBJECTS)
        check_rows<khaoz_tiles_object_slot>(memory_, count_, copied);
    else
        check_rows<khaoz_tiles_marker_slot>(memory_, count_, copied);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): These sizes follow the shared block layout.
native_block::native_block(const block_share& storage, khaoz_tiles_block_kind kind, std::uint32_t count,
                           std::uint32_t text_units) noexcept
    : kind_(kind), count_(count), text_units_(text_units), bytes_(0), memory_(nullptr), share_(storage) {}

} // namespace khaoz::worlddata::tiles
