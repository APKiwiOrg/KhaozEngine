#include "letter_pages.hpp"

#include <algorithm>
#include <exception>
#include <tuple>
#include <utility>

namespace khaoz::render::text {
namespace {

// About two seconds of frames, so that a window which opens again finds its letters.
constexpr uint64_t idle_recordings = 240;
// At the limit, a page that the last frames needed would only be drawn again.
constexpr uint64_t recent_recordings = 8;

uint32_t letter_key(glyph shape, uint32_t quarter) { return uint32_t{shape.index} * letter_pages::shifts + quarter; }

} // namespace

void letter_pages::retire(uint64_t recording) {
    recording_ = recording;
    for (page& entry : pages_) {
        if (entry.open() && recording_ - entry.last_use > idle_recordings)
            close(entry);
    }
    while (open_pages() > page_limit) {
        page* const idle = oldest_idle();
        if (idle == nullptr)
            break;
        close(*idle);
    }
    std::erase_if(sizes_, [&](const auto& entry) { return recording_ - entry.second.last_use_ > idle_recordings; });
}

letter_pages::letters& letter_pages::open(const letter_size& size, const std::shared_ptr<const font>& face) {
    letters& result = sizes_.try_emplace(size, face, size).first->second;
    result.last_use_ = recording_;
    return result;
}

const placed_letter* letter_pages::find(const letters& from, glyph shape, uint32_t quarter) {
    const auto found = from.places_.find(letter_key(shape, quarter));
    if (found == from.places_.end())
        return nullptr;
    page& entry = pages_[found->second.page];
    if (entry.generation != found->second.generation)
        return nullptr;
    entry.last_use = recording_;
    return &found->second;
}

const placed_letter& letter_pages::add(letters& to, glyph shape, uint32_t quarter) {
    const size_t first = fresh_pixels_.size();
    fresh_.reserve(fresh_.size() + 1);
    try {
        const placed_letter place = reserve(to.face_->outlines().draw(to.drawn(shape, quarter), fresh_pixels_));
        const auto entry = to.places_.insert_or_assign(letter_key(shape, quarter), place).first;
        fresh_.push_back({place, first});
        return entry->second;
    } catch (...) {
        fresh_pixels_.resize(first);
        throw;
    }
}

placed_letter letter_pages::reserve(const letter_box& box) {
    const auto width = static_cast<uint32_t>(box.width());
    const auto height = static_cast<uint32_t>(box.height());
    auto place = place_on_shelf(width, height);
    if (!place) {
        const uint32_t index = open_page(std::max({page_extent, width, height}));
        pages_[index].shelves.push_back({0, height, width});
        place = {.page = index, .generation = pages_[index].generation};
    }
    pages_[place->page].last_use = recording_;
    place->box = box;
    return *place;
}

std::optional<placed_letter> letter_pages::place_on_shelf(uint32_t width, uint32_t height) {
    shelf* best = nullptr;
    uint32_t best_page = 0;
    // A shelf may be a quarter higher than the letter. Otherwise a new one wastes less.
    uint32_t best_height = height + height / 4 + 2;
    for (uint32_t index = 0; index < pages_.size(); ++index) {
        for (shelf& row : pages_[index].shelves) {
            if (row.height >= height && row.height < best_height && row.end + width <= pages_[index].extent) {
                best = &row;
                best_page = index;
                best_height = row.height;
            }
        }
    }
    for (uint32_t index = 0; best == nullptr && index < pages_.size(); ++index) {
        page& entry = pages_[index];
        if (entry.open() && entry.bottom() + height <= entry.extent && width <= entry.extent) {
            best = &entry.shelves.emplace_back(entry.bottom(), height, 0);
            best_page = index;
        }
    }
    if (best == nullptr)
        return std::nullopt;
    const placed_letter result{
        .page = best_page, .generation = pages_[best_page].generation, .x = best->end, .y = best->y};
    best->end += width;
    return result;
}

uint32_t letter_pages::open_page(uint32_t extent) {
    if (open_pages() >= page_limit) {
        if (page* const idle = oldest_idle())
            close(*idle);
    }
    auto free = std::ranges::find_if(pages_, [](const page& entry) { return !entry.open(); });
    if (free == pages_.end())
        free = pages_.emplace(pages_.end());
    free->extent = extent;
    return static_cast<uint32_t>(free - pages_.begin());
}

uint32_t letter_pages::open_pages() const noexcept {
    return static_cast<uint32_t>(std::ranges::count_if(pages_, &page::open));
}

letter_pages::page* letter_pages::oldest_idle() {
    page* result = nullptr;
    for (page& entry : pages_) {
        if (entry.open() && recording_ - entry.last_use > recent_recordings &&
            (result == nullptr || entry.last_use < result->last_use))
            result = &entry;
    }
    return result;
}

void letter_pages::close(page& entry) {
    entry.picture.reset();
    entry.shelves.clear();
    entry.extent = 0;
    ++entry.generation;
}

void letter_pages::upload(const gfx::device& device, const texture_factory& create) {
    std::erase_if(fresh_, [&](const fresh_letter& letter) {
        return pages_[letter.place.page].generation != letter.place.generation;
    });
    const auto shelf_of = [](const fresh_letter& letter) { return std::pair{letter.place.page, letter.place.y}; };
    std::ranges::sort(fresh_, {}, [&](const fresh_letter& letter) {
        return std::tuple_cat(shelf_of(letter), std::tuple{letter.place.x});
    });
    std::exception_ptr failure;
    for (auto first = fresh_.begin(); first != fresh_.end();) {
        const auto last = std::find_if(
            first, fresh_.end(), [&](const fresh_letter& letter) { return shelf_of(letter) != shelf_of(*first); });
        page& target = pages_[first->place.page];
        if (target.generation == first->place.generation) {
            try {
                upload_shelf(device, {first, last}, create);
            } catch (...) {
                if (!failure)
                    failure = std::current_exception();
                // Retire the failed picture through its noexcept destructor.
                auto retired = std::move(target.picture);
                close(target);
            }
        }
        first = last;
    }
    fresh_.clear();
    fresh_pixels_.clear();
    if (failure)
        std::rethrow_exception(failure);
}

void letter_pages::upload_shelf(const gfx::device& device, std::span<const fresh_letter> letters,
                                const texture_factory& create) {
    const placed_letter& first = letters.front().place;
    const placed_letter& last = letters.back().place;
    page& target = pages_[first.page];
    if (!target.picture.borrow().id()) {
        const gfx::texture_desc desc{.width = target.extent,
                                     .height = target.extent,
                                     .format = gfx::pixel_format::r8_unorm,
                                     .usage = gfx::texture_usage::sampled};
        target.picture = create ? create(desc) : device.create_texture(desc);
    }
    const auto width = last.x + static_cast<uint32_t>(last.box.width()) - first.x;
    int height = 0;
    for (const fresh_letter& letter : letters)
        height = std::max(height, letter.place.box.height());
    strip_.assign(size_t{width} * static_cast<size_t>(height), 0);
    for (const fresh_letter& letter : letters) {
        const auto letter_width = static_cast<size_t>(letter.place.box.width());
        for (size_t row = 0; row < static_cast<size_t>(letter.place.box.height()); ++row)
            std::ranges::copy(std::span{fresh_pixels_}.subspan(letter.first_pixel + row * letter_width, letter_width),
                              strip_.begin() + static_cast<std::ptrdiff_t>(row * width + letter.place.x - first.x));
    }
    device.upload_texture(target.picture.borrow(),
                          {.width = width, .height = static_cast<uint32_t>(height), .x = first.x, .y = first.y},
                          std::as_bytes(std::span{strip_}));
}

page_use letter_pages::use() const noexcept {
    page_use result{};
    for (const page& entry : pages_) {
        result.pages += entry.open();
        result.bytes += uint64_t{entry.extent} * entry.extent;
    }
    result.over_limit = result.pages - std::min(result.pages, page_limit);
    return result;
}

void letter_pages::abandon() noexcept {
    for (page& entry : pages_)
        entry.picture.abandon();
}

} // namespace khaoz::render::text
