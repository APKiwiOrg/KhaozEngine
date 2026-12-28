#pragma once

#include "worlddata/store/document.hpp"
#include "worlddata/store/document_registry.hpp"

#include <atomic>

namespace khaoz::worlddata {

// Writer permissions belong to the live token. Retained versions only carry immutable progress.
struct registered_document {
    explicit registered_document(uint64_t id) : lineage(id) {}

    const uint64_t lineage;
    document data;
    bool catalog_active = false;
};

class document_lineages {
  public:
    explicit document_lineages(uint64_t first = 1) : next_(first) {}

    [[nodiscard]] khaoz_status create(auto& table, khaoz_worldstore_token& token) {
        token = 0;
        auto id = next_.load(std::memory_order_relaxed);
        // Reserve before registration. A failed insertion burns its id, and the first tag bit ends the sequence.
        while (id != 0 && id < (uint64_t{1} << 36u)) {
            if (next_.compare_exchange_weak(id, id + 1, std::memory_order_relaxed))
                return table.insert(std::make_shared<registered_document>(id), token);
        }
        return KHAOZ_ERROR_UNSUPPORTED;
    }

  private:
    std::atomic<uint64_t> next_;
};

[[nodiscard]] khaoz_status acquire_document(khaoz_worldstore_token token, std::shared_ptr<registered_document>& value);
[[nodiscard]] khaoz_status acquire_leased_version(khaoz_worldstore_token token, std::shared_ptr<const version>& value,
                                                  std::uint64_t& lineage);
[[nodiscard]] khaoz_status prepare_leased_version(document& owner, std::uint64_t lineage,
                                                  khaoz_worldstore_lease_info& info);

} // namespace khaoz::worlddata
