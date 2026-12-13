#include "worlddata/tiles/manifest_input.hpp"

#include <cstdlib>
#include <fstream>
#include <iterator>
#include <ostream>
#include <string>

int main() try {
    std::ifstream input("scalars.utf8", std::ios::binary);
    if (!input)
        return EXIT_FAILURE;
    const std::string scalars{std::istreambuf_iterator<char>(input), std::istreambuf_iterator<char>()};
    std::ofstream output("folded.utf8", std::ios::binary);
    output << khaoz::worlddata::tiles::folded_member_name(scalars);
    output.close();
    return input.bad() || !output ? EXIT_FAILURE : EXIT_SUCCESS;
} catch (...) {
    return EXIT_FAILURE;
}
