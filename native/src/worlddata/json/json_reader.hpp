#pragma once

#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <string_view>

struct yyjson_doc;
struct yyjson_val;

namespace khaoz::worlddata::json {

enum class value_kind : std::uint8_t { missing, null, boolean, number, string, array, object };

class node {
  public:
    [[nodiscard]] value_kind kind() const noexcept;
    [[nodiscard]] node find(std::string_view key) const noexcept;
    [[nodiscard]] node at(std::size_t index) const noexcept;
    [[nodiscard]] std::size_t size() const noexcept;
    [[nodiscard]] std::string_view string() const noexcept;
    [[nodiscard]] std::string_view number_text() const noexcept;
    [[nodiscard]] std::optional<bool> boolean() const noexcept;

  private:
    friend class reader;
    explicit node(const yyjson_val* value) noexcept;

    const yyjson_val* value_;
};

class reader {
  public:
    explicit reader(std::string_view text) noexcept;
    [[nodiscard]] bool valid() const noexcept;
    [[nodiscard]] node root() const noexcept;

  private:
    struct doc_deleter {
        void operator()(yyjson_doc* document) const noexcept;
    };

    std::unique_ptr<yyjson_doc, doc_deleter> document_;
};

[[nodiscard]] bool parse_number(std::string_view text, float& value) noexcept;
[[nodiscard]] bool parse_number(std::string_view text, double& value) noexcept;

} // namespace khaoz::worlddata::json
