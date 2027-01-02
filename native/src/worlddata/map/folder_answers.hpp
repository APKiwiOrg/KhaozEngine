#pragma once

#include "folder_ground_weight.hpp"
#include "folder_names.hpp"
#include "folder_plant_limits.hpp"

#include "../common/sha256.hpp"

#include <cstdint>
#include <memory>
#include <optional>
#include <string>
#include <string_view>
#include <variant>

namespace khaoz::worlddata::map {

/// Why a file of a map folder gives no content. None of them means empty.
enum class folder_fault : std::uint8_t {
    missing,
    over_limit,
    wrong_length,
    wrong_hash,
    /// A link, a folder or a device stands in the place of the file.
    not_a_plain_file,
    /// The operating system refused to read the file.
    unreadable,
    /// The last line is not there.
    cut,
    /// The bytes are not the one canonical form of rows that this kind of file may have.
    malformed,
    other_version,
    other_map,
    other_owner,
    out_of_range,
    /// A number is not one that its square has given, or a name or a number is there twice.
    number_refused,
    /// A row names something that does not exist.
    missing_target,
    /// The start page changed since the map was opened, so a save ran in between.
    newer_revision,
    /// The start page is gone or not readable. Only a rebuild makes it again.
    rebuild_needed,
    /// A model has another box than the pages were made with.
    models_changed,
    /// The content would take more memory than the caller allows.
    over_budget,
    out_of_memory,
    plant_fanout,
    plant_rule_work,
    /// The raster of a plant layer starts at another sample than 0, and this version reads no such layer.
    raster_start
};

/// How a page names a file.
struct file_ref {
    digest256 sha256;
    std::uint64_t bytes;

    bool operator==(const file_ref&) const = default;
};

/// A thing by its kind, in the word of the format, and its plain name.
struct named_thing {
    std::string_view kind;
    std::string name;

    bool operator==(const named_thing&) const = default;
};

/// What a refused row is about, and what it looks for in vain.
struct failure_names {
    named_thing thing;
    std::optional<named_thing> target{};
};

struct folder_failure {
    folder_fault fault;
    folder_file file;
    std::optional<file_ref> expected{};
    std::optional<std::uint64_t> found_bytes{};
    std::optional<digest256> found_sha256{};
    /// The line of the first row that is wrong, counted from one.
    std::optional<std::uint64_t> line{};
    std::optional<std::int64_t> number{};
    std::optional<plant_fanout> fanout{};
    std::optional<plant_rule_work> rule_work{};
    /// Shared, so that an answer is copied without memory.
    std::shared_ptr<const failure_names> names{};
    /// For the ground of a square that is over its limit.
    std::shared_ptr<const heaviest_floor> heaviest{};
};

template <typename Value> using folder_answer = std::variant<Value, folder_failure>;

/// The name of a fault as the format writes it.
[[nodiscard]] std::string_view fault_name(folder_fault fault) noexcept;
/// One line for a person, with the file, what the page expects and what is there.
[[nodiscard]] std::string describe(const folder_failure& failure);

} // namespace khaoz::worlddata::map
