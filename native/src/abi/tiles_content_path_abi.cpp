#include "abi_guard.hpp"
#include "tiles_file_io.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/file_admission.hpp"

#include <array>
#include <cstring>

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

khaoz_status KHAOZ_CALL khaoz_tiles_resolve_content_path(const khaoz_tiles_file_path* root,
                                                         const khaoz_tiles_file_path* directory,
                                                         const khaoz_tiles_text_view* reference, uint16_t* path,
                                                         uint32_t capacity, uint32_t* required,
                                                         khaoz_tiles_refusal* refusal) {
    const auto root_inputs = path_ranges(root);
    const auto directory_inputs = path_ranges(directory);
    const auto reference_input = output_range(reference);
    const std::array inputs{root_inputs[0],      root_inputs[1],
                            directory_inputs[0], directory_inputs[1],
                            reference_input,     reference_input.valid ? text_buffer(*reference) : output_range{}};
    const std::array outputs{output_range(path, capacity)};
    if (!clear_product_records(inputs, outputs, required, refusal))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (const auto status = check_descriptor(root); status != KHAOZ_OK)
        return status;
    if (const auto status = check_descriptor(directory); status != KHAOZ_OK)
        return status;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto root_path = read_file_path(*root);
        const auto directory_path = read_file_path(*directory);
        const auto name = read_file_text(*reference);
        if (!root_path || !directory_path || !name)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto resolved =
            files::resolve_content_path(native_file_path(*root_path), native_file_path(*directory_path), *name);
        if (const auto* error = std::get_if<files::error>(&resolved)) {
            refusal_detail failure;
            const auto source = file_source(*name, {});
            const auto status =
                refuse_file_read(failure, *error, KHAOZ_TILES_REASON_WORLD_FILE_PATH_UNSAFE, source, false);
            if (failure.reason == KHAOZ_TILES_REASON_WORLD_FILE_PATH_UNSAFE)
                failure.field = "contentRoot";
            return input_result(status, failure, *refusal);
        }
        const auto real_path = std::get<std::filesystem::path>(resolved).u16string();
        if (real_path.size() > UINT32_MAX)
            return KHAOZ_ERROR_UNSUPPORTED;
        *required = static_cast<uint32_t>(real_path.size());
        if (capacity < *required)
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        if (!real_path.empty())
            std::memcpy(path, real_path.data(), real_path.size() * sizeof(char16_t));
        return KHAOZ_OK;
    });
}
