#pragma once

#include "map_window_oracle.hpp"

namespace map_window_oracle {

[[nodiscard]] std::string document_digest(std::string_view bytes);
[[nodiscard]] std::shared_ptr<const open_map> open_file(std::string_view path);
[[nodiscard]] std::shared_ptr<const open_map> open_document(std::string_view document);
[[nodiscard]] std::shared_ptr<const scene_generation> capture_fixture(const open_map& map, std::string_view assets);

void save_sample(std::string_view name, std::string_view document);
[[nodiscard]] bool export_only();

/// No answer is refused by both sides. Names the roofs that a case accepts as visible from beside its window.
void check_nothing_refused(const comparison& answer);
/// Equal in every answer that the window asks for, with none of them refused by both sides.
void check_fully_equal(const comparison& answer);

} // namespace map_window_oracle
