#pragma once

#include "token_reader.hpp"

#include <cstddef>
#include <cstdint>
#include <exception>
#include <functional>
#include <memory>
#include <optional>
#include <string_view>

struct yyjson_doc;
struct yyjson_val;

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::json {

struct invalid_text final : std::exception {};

enum class value_kind : std::uint8_t { missing, null, boolean, number, string, array, object };

enum class number_status : std::uint8_t { parsed, malformed, partial };
enum class duplicate_policy : std::uint8_t { last_wins, refuse };
enum class name_matching : std::uint8_t { exact, ordinal_ignore_case_ascii };
enum class lookup_status : std::uint8_t { found, missing, duplicate };

struct lookup_result;
struct text_marks;

class node {
  public:
    [[nodiscard]] value_kind kind() const noexcept;
    [[nodiscard]] lookup_result find(std::string_view key, duplicate_policy duplicates, name_matching matching) const;
    void for_each_member(const std::function<void(std::string_view, node)>& visit) const;
    void for_each_member_node(const std::function<void(node, node)>& visit) const;
    void for_each_element(const std::function<void(std::size_t, node)>& visit) const;
    [[nodiscard]] node at(std::size_t index) const noexcept;
    [[nodiscard]] std::size_t size() const noexcept;
    [[nodiscard]] bool document_has_invalid_text() const noexcept { return marks_ != nullptr; }
    [[nodiscard]] text_fault fault() const noexcept;
    [[nodiscard]] std::string_view string() const;
    /// The raw bytes of a string with a fault, else empty. They are unchecked, so never give them to unescaped().
    [[nodiscard]] std::string_view faulty_raw_text() const noexcept;
    [[nodiscard]] std::string_view number_text() const noexcept;
    [[nodiscard]] std::optional<bool> boolean() const noexcept;

  private:
    friend class reader;
    node(const yyjson_val* value, const text_marks* marks) noexcept;

    const yyjson_val* value_;
    const text_marks* marks_;
};

struct lookup_result {
    lookup_status status;
    node value;
};

class reader {
  public:
    /// False for input that is not JSON, and std::bad_alloc when memory runs out.
    [[nodiscard]] static bool read(std::string_view text, const std::function<void(const fp::FpScope&, node)>& visit,
                                   read_options options = {});

  private:
    reader() = default;

    struct doc_deleter {
        void operator()(yyjson_doc* document) const noexcept;
    };

    std::unique_ptr<yyjson_doc, doc_deleter> document_;
};

[[nodiscard]] number_status parse_number(const fp::FpScope&, std::string_view text, float& value) noexcept;
[[nodiscard]] number_status parse_number(const fp::FpScope&, std::string_view text, double& value) noexcept;

} // namespace khaoz::worlddata::json
