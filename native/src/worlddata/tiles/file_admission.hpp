#pragma once

#include "../files/folder_read.hpp"
#include "manifest_input.hpp"

namespace khaoz::worlddata::tiles {

struct file_bound {
    std::string_view field;
    std::uint64_t actual;
    std::uint64_t limit;
};

[[nodiscard]] std::filesystem::path native_file_path(std::u16string_view path);
[[nodiscard]] files::entry_name engine_file_name(std::u16string_view spelling);
[[nodiscard]] std::string file_source(std::u16string_view directory, std::span<const files::entry_name> relative);

[[nodiscard]] khaoz_status refuse_file_read(refusal_detail& refusal, const files::error& error,
                                            khaoz_tiles_refusal_reason reason, std::string_view source,
                                            bool byte_input);
[[nodiscard]] khaoz_status refuse_file_read(refusal_detail& refusal, const files::read_failure& failure,
                                            khaoz_tiles_refusal_reason reason, std::string_view source,
                                            bool byte_input);
[[nodiscard]] khaoz_status refuse_file_limit(refusal_detail& refusal, std::string_view source, file_bound bound);
[[nodiscard]] khaoz_status check_json_budget(manifest_input input, refusal_detail& refusal);

} // namespace khaoz::worlddata::tiles
