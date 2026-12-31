#include "font_refusal.hpp"

#include <string>

namespace khaoz::render::text {
namespace {

const char* describe(khaoz_text_reason reason) {
    switch (reason) {
    case KHAOZ_TEXT_REASON_DESCRIPTOR:
        return "The text descriptor is missing or has another size or version";
    case KHAOZ_TEXT_REASON_TOKEN:
        return "The font is not open";
    case KHAOZ_TEXT_REASON_COUNT:
        return "A text or line buffer is missing or too long";
    case KHAOZ_TEXT_REASON_NONFINITE:
        return "A text number is not finite";
    case KHAOZ_TEXT_REASON_RANGE:
        return "A text number is outside its limits";
    case KHAOZ_TEXT_REASON_FLAGS:
        return "A text flag, option or alignment is unknown";
    case KHAOZ_TEXT_REASON_FONT_FORMAT:
        return "The font is not a TrueType file";
    case KHAOZ_TEXT_REASON_FONT_TABLE:
        return "A font table is missing, cut off or damaged";
    case KHAOZ_TEXT_REASON_FONT_DATA:
        return "The font holds data that its reader does not know";
    case KHAOZ_TEXT_REASON_GAP:
        return "A paragraph gap does not match its placeholder or dimensions";
    default:
        return "The text call was refused";
    }
}

std::string message(khaoz_text_reason reason, uint32_t table) {
    std::string text = describe(reason);
    if (table != 0) {
        text += ": ";
        for (const uint32_t shift : {24U, 16U, 8U, 0U})
            text += static_cast<char>(table >> shift & 0xffU);
    }
    return text;
}

} // namespace

refused::refused(khaoz_text_reason why, uint32_t font_table)
    : std::runtime_error(message(why, font_table)), reason(why), table(font_table) {}

void assertion_failed() { throw refused{KHAOZ_TEXT_REASON_FONT_DATA}; }

} // namespace khaoz::render::text
