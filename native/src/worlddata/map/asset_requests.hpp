#pragma once

#include "asset_graph.hpp"

#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <variant>

namespace khaoz::worlddata::map {

struct asset_request_limits {
    std::optional<std::uint64_t> rounds{};
    std::optional<std::uint64_t> entries{};
    std::optional<std::uint64_t> bytes{};
};

class asset_request_draft;

struct asset_request {
    const asset_reference* reference = nullptr;
    asset_resource_kind kind = asset_resource_kind::manifest;
};

struct asset_unavailable {};
using asset_reply = std::variant<std::span<const std::byte>, asset_unavailable, refusal>;

/// The eligible read has one slot so a source with side effects observes exactly the managed read order.
class asset_requests {
  public:
    explicit asset_requests(std::span<const std::optional<asset_reference_input>> roots,
                            asset_request_limits limits = {}) noexcept;
    ~asset_requests();
    asset_requests(const asset_requests&) = delete;
    asset_requests& operator=(const asset_requests&) = delete;

    /// The reference and request list are borrowed until the next reply or destruction.
    [[nodiscard]] std::span<const asset_request> requests() const noexcept;
    /// The reply bytes are borrowed for this call only. A terminal request set ignores further replies.
    void answer(asset_reply reply) noexcept;
    [[nodiscard]] const refusal* failure() const noexcept { return failed_ ? &*failed_ : nullptr; }
    [[nodiscard]] std::shared_ptr<const asset_graph> graph() const noexcept { return graph_; }

  private:
    void advance();
    void fail(refusal error) noexcept;

    std::unique_ptr<asset_request_draft> draft_;
    std::shared_ptr<const asset_graph> graph_;
    std::optional<refusal> failed_;
    asset_request next_;
};

} // namespace khaoz::worlddata::map
