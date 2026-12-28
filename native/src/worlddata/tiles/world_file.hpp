#pragma once

#include "file_admission.hpp"

#include <memory>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::tiles {

struct world_capture {
    std::vector<std::byte> bytes;
    std::string source;
    khaoz_tiles_folder_id folder;
    khaoz_tiles_file_revision revision;
};

struct opened_world {
    std::shared_ptr<const world_capture> capture;
    std::string rows;
};

[[nodiscard]] khaoz_status capture_world(std::u16string_view directory, world_capture& capture,
                                         refusal_detail& refusal);
[[nodiscard]] khaoz_status open_world(const fp::FpScope& scope, opened_world& world,
                                      std::optional<std::string_view> migrated, khaoz_tiles_file_world_info& info,
                                      refusal_detail& refusal);
[[nodiscard]] std::string_view file_byte_text(std::span<const std::byte> bytes) noexcept;

} // namespace khaoz::worlddata::tiles
