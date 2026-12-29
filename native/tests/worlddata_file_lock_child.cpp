#include "worlddata/files/folder_write.hpp"

int wmain(int argc, wchar_t** argv) {
    using namespace khaoz::worlddata::files;
    if (argc != 3)
        return 2;
    for (int index = 1; index < argc; ++index) {
        const auto acquired = locked_folder::acquire(argv[index], false);
        const auto* failure = std::get_if<error>(&acquired);
        if (!failure || failure->reason != io_reason::lock_busy)
            return 1;
    }
    return 0;
}
