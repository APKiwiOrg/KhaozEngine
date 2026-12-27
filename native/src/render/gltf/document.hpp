#pragma once

#include "byte_view.hpp"
#include "content_checks.hpp"
#include "tables.hpp"
#include "work.hpp"

#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <string>
#include <vector>

// The entry of the reader. A model is opened, which names the files it needs, and then loaded with their bytes.
// Both refuse with khaoz::render::gltf::refused.
namespace khaoz::render::gltf {

// none is a caller that loads from bytes and has no files, for which every external uri is a refusal.
enum class file_access : std::uint8_t { files, none };

struct external_request {
    std::string path;            // relative to the folder of the model, normalised
    std::uint32_t levels_up = 0; // the caller refuses what leaves its root
    gltf_table table = gltf_table::buffers;
    std::uint32_t index = 0;
};

struct opened_document {
    document_tables tables;
    std::optional<byte_view> binary; // the binary chunk, which borrows the file
    std::vector<external_request> requests;
};

[[nodiscard]] opened_document open_document(std::span<const std::byte> file, file_access access, work_count& work);

struct loaded_document {
    document_tables tables;
    checked_content content;
    std::vector<byte_view> images; // the encoded bytes of each image, empty without any
};

// files holds the bytes of each request in order. The result borrows the file and these.
[[nodiscard]] loaded_document load_document(opened_document opened, std::span<const std::span<const std::byte>> files,
                                            work_count& work);

} // namespace khaoz::render::gltf
