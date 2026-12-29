#pragma once

#include "accessor_layout.hpp"
#include "image_sniff.hpp"
#include "node_checks.hpp"
#include "tables.hpp"
#include "work.hpp"

#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render::gltf {

struct checked_content {
    std::vector<checked_view> views;
    std::vector<checked_accessor> accessors;
    node_forest forest;
    std::vector<std::uint32_t> mesh_uses;
    std::vector<image_kind> images; // by the bytes of its view, until load_document has those of a uri
};

// Every check of a document that needs its bytes. The views of the result borrow the buffers.
[[nodiscard]] checked_content check_content(const document_tables& tables, std::span<const byte_view> buffers,
                                            work_count& work);

} // namespace khaoz::render::gltf
