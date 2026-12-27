#pragma once

#include "json_value.hpp"
#include "normal_form.hpp"
#include "refusal_error.hpp"
#include "surface_pages.hpp"

#include <cstddef>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::map {

struct root_rational;

/// What a pass over the values needs beside the text. path follows the value being read.
struct value_reading {
    const fp::FpScope& document_fp;
    /// The feature types the caller's game registers, empty for the four of the engine.
    std::span<const std::string_view> feature_types;
    bool unknown_feature = false;
    std::string path = "$";
};

/// Extends the path by a member or an element and takes it back.
class path_step {
  public:
    path_step(value_reading& reading, std::string_view member);
    path_step(value_reading& reading, std::size_t index);
    path_step(const path_step&) = delete;
    path_step& operator=(const path_step&) = delete;
    ~path_step() {
        while (path_.size() > length_)
            path_.pop_back();
    }

  private:
    std::string& path_;
    std::size_t length_;
};

/// The refusal of a value that C#'s serializer cannot turn into its type.
[[noreturn]] void refuse_value(std::string_view path);
/// The refusal of a file on which C# fails with an error that is no document refusal.
[[noreturn]] void refuse_unreadable();
/// The text of a name or string, refused where C# cannot read it.
[[nodiscard]] std::string readable_text(const raw_text& text);
/// A number as binary32, as C#'s reader parses it.
[[nodiscard]] float binary32_of(const value_reading& reading, const json_value& value);
[[nodiscard]] std::optional<std::int64_t> whole_of(const json_value& value) noexcept;
/// A member of an object by name without case, nothing for a value that is no object.
[[nodiscard]] std::optional<json_value> member_named(const json_value& from, std::string_view name);

/// Reads one value of the type table and refuses it as C#'s serializer does.
void check_value(std::size_t value, const json_value& from, value_reading& reading);
/// Writes one checked value as C#'s serializer writes it.
void write_value(std::size_t value, const json_value& from, form_writer& out, value_reading& reading);

void check_object(std::size_t type, const json_value& from, value_reading& reading);
/// The values of an object's members by their place in the type table.
[[nodiscard]] std::vector<std::optional<json_value>> table_members(std::size_t type, const json_value& from);
/// Appends the members of an object to write, in C#'s written order. found must outlive the writing.
void write_members(std::size_t type, const std::vector<std::optional<json_value>>& found, form_writer& out,
                   value_reading& reading, std::vector<form_writer::member>& members);
void write_object(std::size_t type, const json_value& from, form_writer& out, value_reading& reading);

// The values that a C# converter of their own decides.
[[nodiscard]] std::int64_t numeric_id_of(const json_value& from, bool allow_zero);
void check_numeric_id(const json_value& from, bool allow_zero);
void write_numeric_id(const json_value& from, form_writer& out);
[[nodiscard]] root_rational rational_of(const json_value& from);
void check_rational(const json_value& from);
void write_rational(const json_value& from, form_writer& out);
/// MapPatchKeyConverter's reading, with its refusals.
[[nodiscard]] surface_page_key patch_key_of(const json_value& from);
void check_patch_key(const json_value& from);
void write_patch_key(const json_value& from, form_writer& out);
void check_feature(const json_value& from, value_reading& reading);
void write_feature(const json_value& from, form_writer& out, value_reading& reading);
void check_shape(const json_value& from, value_reading& reading);
void write_shape(const json_value& from, form_writer& out, value_reading& reading);
/// Returns the sculpt cell size.
float check_terrain_overrides(const json_value& from, value_reading& reading);

} // namespace khaoz::worlddata::map
