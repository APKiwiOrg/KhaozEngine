#include "folder_os.hpp"

#include <algorithm>
#include <array>

namespace khaoz::worlddata::files {
namespace {

bool equals_device(std::u16string_view name, std::u16string_view device) noexcept {
    return std::ranges::equal(name, device, [](char16_t letter, char16_t upper) {
        return letter == upper || (letter >= u'a' && letter <= u'z' && letter - u'a' + u'A' == upper);
    });
}

bool is_device(std::u16string_view name) noexcept {
    auto stem = name;
    stem.remove_suffix(stem.size() - std::min(stem.size(), stem.find(u'.')));
    while (!stem.empty() && stem.back() == u' ')
        stem.remove_suffix(1);
    constexpr std::array<std::u16string_view, 6> devices = {u"CON", u"PRN", u"AUX", u"NUL", u"CONIN$", u"CONOUT$"};
    if (std::ranges::any_of(devices, [&](auto device) { return equals_device(stem, device); }))
        return true;
    if (stem.size() != 4 ||
        std::u16string_view(u"123456789\u00B9\u00B2\u00B3").find(stem.back()) == std::u16string_view::npos)
        return false;
    stem.remove_suffix(1);
    return equals_device(stem, u"COM") || equals_device(stem, u"LPT");
}

} // namespace

bool valid_name(std::u16string_view name) noexcept {
    return !name.empty() && name.back() != u'.' && name.back() != u' ' &&
           std::ranges::none_of(name,
                                [](char16_t character) {
                                    return character < u' ' || std::u16string_view(u"/\\:*?\"<>|").find(character) !=
                                                                   std::u16string_view::npos;
                                }) &&
           !is_device(name);
}

result<entry_name> entry_name::parse(std::u16string_view component) {
    if (!valid_name(component))
        return path_error(operation::open_file);
    try {
        entry_name name;
        name.text_ = component;
        return name;
    } catch (const std::bad_alloc&) {
        return path_error(operation::open_file, io_reason::out_of_memory);
    }
}

std::u16string_view entry_name::text() const noexcept { return text_; }

} // namespace khaoz::worlddata::files
