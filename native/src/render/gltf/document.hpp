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

// The entry of the reader. A model is opened, which names each file it needs once, and then loaded with their bytes.
// A caller reads at most limits::file_bytes of one file and limits::external_bytes of all of them, and stops there.
// Out of both can come khaoz::render::gltf::refused, std::bad_alloc, and std::invalid_argument from load_document
// for a number of files that is not the number of requests.
namespace khaoz::render::gltf {

// none is a caller that loads from bytes and has no files, for which every external uri is a refusal.
enum class file_access : std::uint8_t { files, none };

struct external_request {
    std::string uri;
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

// Its views borrow the file, the given bytes and the data uris inside its own tables, so it moves and is never copied.
struct loaded_document {
    loaded_document() = default;
    loaded_document(const loaded_document&) = delete;
    loaded_document& operator=(const loaded_document&) = delete;
    loaded_document(loaded_document&&) = default;
    loaded_document& operator=(loaded_document&&) = default;
    ~loaded_document() = default;

    document_tables tables;
    checked_content content;
    std::vector<byte_view> images; // the encoded bytes of each image, empty without any
};

// files holds the bytes of each request in order.
[[nodiscard]] loaded_document load_document(opened_document&& opened, std::span<const std::span<const std::byte>> files,
                                            work_count& work);

} // namespace khaoz::render::gltf
