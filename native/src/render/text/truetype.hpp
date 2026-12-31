#pragma once

#include <cstdint>
#include <memory>
#include <span>

namespace khaoz::render::text {

struct vertical_metrics {
    int ascent;
    int descent;
    int line_gap;
};

// All numbers are font units. The file outlives this object and has passed check_tables.
class truetype {
  public:
    explicit truetype(std::span<const uint8_t> file);
    ~truetype();
    truetype(const truetype&) = delete;
    truetype& operator=(const truetype&) = delete;

    [[nodiscard]] vertical_metrics vertical() const;
    // Zero when the font has no letter for the character.
    [[nodiscard]] uint32_t find(char32_t code) const;
    [[nodiscard]] int advance(uint32_t letter) const;
    [[nodiscard]] int kerning(uint32_t left, uint32_t right) const;

  private:
    struct reader;
    std::unique_ptr<const reader> reader_;
};

} // namespace khaoz::render::text
