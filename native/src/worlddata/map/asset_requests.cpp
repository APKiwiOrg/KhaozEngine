#include "asset_requests.hpp"

#include "asset_graph_check.hpp"
#include "refusal_error.hpp"
#include "root_surfaces.hpp"

#include <algorithm>
#include <limits>
#include <new>
#include <set>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

void charge(std::uint64_t& used, std::uint64_t more, std::optional<std::uint64_t> limit, std::string_view budget,
            const asset_reference& resource) {
    asset_entry_budget meter{used, limit};
    if (const auto meter_error = meter.add(more)) {
        auto error = refusal(meter_error->reason)
                         .budget(budget)
                         .limit(meter_error->limit())
                         .resource_id(std::string_view(resource.id));
        if (budget == "AssetBytes")
            error.actual_byte_count(meter_error->actual_count());
        else
            error.actual_count(meter_error->actual_count());
        reject(error);
    }
    used = meter.used;
}

// The managed closure already holds every payload, so a second copy is kept only where this side decodes it later.
bool decoded_later(asset_resource_kind kind) noexcept {
    using enum asset_resource_kind;
    switch (kind) {
    case collider:
    case selection:
    case surface:
    case light:
    case prefab:
        return true;
    case manifest:
    case mesh:
    case material:
    case lod:
        break;
    }
    return false;
}

} // namespace

class asset_request_draft {
  public:
    explicit asset_request_draft(asset_request_limits limits)
        : graph_(new asset_graph()), limits_(limits), entries_{0, limits.entries} {}

    void register_root(const std::optional<asset_reference_input>& root) {
        if (const auto error = check_asset_reference(root, "$.reference"))
            reject(*error);
        if (const auto error = entries_.add(1))
            reject(*error);
        asset_resource row;
        const auto input = root.value_or(asset_reference_input{});
        row.reference = {std::string(input.id.value_or("")), std::string(input.path.value_or("")),
                         std::string(input.sha256.value_or("")), input.payload_version};
        auto& node = register_resource(std::move(row));
        graph_->roots_.push_back(&node.declaration_.reference);
    }

    [[nodiscard]] asset_request next() {
        if (pending_.empty())
            return {};
        const auto& row = graph_->resources_[*pending_.begin()]->declaration_;
        charge(rounds_, 1, limits_.rounds, "AssetRounds", row.reference);
        return {&row.reference, row.kind};
    }

    void accept(asset_reply reply) {
        const auto index = *pending_.begin();
        auto& node = *graph_->resources_[index];
        const auto& address = node.declaration_.reference;
        if (const auto* source_error = std::get_if<refusal>(&reply))
            reject(*source_error);
        const auto* bytes = std::get_if<std::span<const std::byte>>(&reply);
        if (bytes == nullptr)
            reject(refusal(reason::asset_payload_unreadable)
                       .resource_id(std::string_view(address.id))
                       .expected_hash(std::string_view(address.sha256))
                       .path(std::string_view(address.path)));
        charge(bytes_, bytes->size(), limits_.bytes, "AssetBytes", address);
        const auto actual = hex_text(sha256(*bytes));
        if (actual != address.sha256)
            reject(refusal(reason::digest_mismatch)
                       .digest_kind("resource bytes")
                       .resource_id(std::string_view(address.id))
                       .path(std::string_view(address.path))
                       .expected_hash(std::string_view(address.sha256))
                       .actual_hash(std::string_view(actual)));

        node.byte_count_ = bytes->size();
        if (decoded_later(node.declaration_.kind))
            node.payload_.assign(bytes->begin(), bytes->end());

        pending_.erase(pending_.begin());
        if (node.declaration_.kind == asset_resource_kind::manifest) {
            auto result = read_asset_manifest(*bytes, address.id, entries_);
            if (const auto* error = std::get_if<refusal>(&result))
                reject(*error);
            register_manifest(index, std::move(*std::get_if<asset_manifest>(&result)));
        }
    }

    [[nodiscard]] std::shared_ptr<const asset_graph> finish() {
        std::vector<const asset_descriptor*> authored;
        authored.reserve(graph_->assets_.size());
        for (const auto& asset : graph_->assets_)
            authored.push_back(asset.get());
        asset_wire::check_asset_graph(*graph_, edges_, authored, graph_->resource_ids_);
        graph_->finish();
        return std::move(graph_);
    }

  private:
    struct pending_order {
        const asset_graph* graph;

        [[nodiscard]] bool operator()(std::size_t left, std::size_t right) const noexcept {
            return ordinal_less{}(graph->resource_at(left).declaration().reference.id,
                                  graph->resource_at(right).declaration().reference.id);
        }
    };

    verified_asset_resource& register_resource(asset_resource row) {
        if (graph_->resource_ids_.contains(row.reference.id))
            reject(refusal(reason::identity_duplicate)
                       .resource_id(std::string_view(row.reference.id))
                       .subject_kind("resource"));
        const auto index = graph_->resources_.size();
        auto node = std::make_unique<verified_asset_resource>();
        node->declaration_ = std::move(row);
        auto& inserted = *node;
        graph_->resources_.push_back(std::move(node));
        graph_->resource_ids_.try_emplace(inserted.declaration_.reference.id, index);
        edges_.emplace_back();
        pending_.insert(index);
        return inserted;
    }

    void register_manifest(std::size_t owner, asset_manifest manifest) {
        entries_.used += manifest.entry_count;
        for (auto& row : manifest.assets) {
            if (graph_->asset_ids_.contains(row.id))
                reject(refusal(reason::identity_duplicate).asset_id(std::string_view(row.id)).subject_kind("asset"));
            auto asset = std::make_unique<asset_descriptor>(std::move(row));
            asset->for_each_reference([&](std::string_view id, asset_resource_kind) { edges_[owner].push_back(id); });
            graph_->asset_ids_.try_emplace(asset->id, graph_->assets_.size());
            graph_->assets_.push_back(std::move(asset));
        }
        for (auto& row : manifest.resources) {
            const auto& child = register_resource(std::move(row));
            edges_[owner].push_back(child.declaration_.reference.id);
        }
    }

    std::shared_ptr<asset_graph> graph_;
    asset_request_limits limits_;
    asset_entry_budget entries_;
    std::uint64_t rounds_ = 0;
    std::uint64_t bytes_ = 0;
    asset_wire::asset_edges edges_;
    std::set<std::size_t, pending_order> pending_{pending_order{graph_.get()}};
};

asset_requests::asset_requests(std::span<const std::optional<asset_reference_input>> roots,
                               asset_request_limits limits) noexcept {
    try {
        draft_ = std::make_unique<asset_request_draft>(limits);
        for (const auto& root : roots)
            draft_->register_root(root);
        advance();
    } catch (const refusal_error& error) {
        fail(error.detail);
    } catch (const std::bad_alloc&) {
        fail(refusal(reason::out_of_memory));
    } catch (const std::length_error&) {
        fail(refusal(reason::out_of_memory));
    }
}

asset_requests::~asset_requests() = default;

std::span<const asset_request> asset_requests::requests() const noexcept {
    return next_.reference ? std::span<const asset_request>(&next_, 1) : std::span<const asset_request>{};
}

void asset_requests::answer(asset_reply reply) noexcept {
    if (!draft_)
        return;
    try {
        draft_->accept(std::move(reply));
        advance();
    } catch (const refusal_error& error) {
        fail(error.detail);
    } catch (const std::bad_alloc&) {
        fail(refusal(reason::out_of_memory));
    } catch (const std::length_error&) {
        fail(refusal(reason::out_of_memory));
    }
}

void asset_requests::advance() {
    next_ = draft_->next();
    if (!next_.reference) {
        graph_ = draft_->finish();
        draft_.reset();
    }
}

void asset_requests::fail(refusal error) noexcept {
    failed_ = std::move(error);
    next_ = {};
    draft_.reset();
}

} // namespace khaoz::worlddata::map
