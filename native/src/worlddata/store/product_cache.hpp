#pragma once

#include "version.hpp"

#include <algorithm>
#include <functional>
#include <map>
#include <mutex>
#include <typeindex>

namespace khaoz::worlddata {

using product_key = block_key;

uint64_t product_generation(std::span<const block_key> inputs, const version& snapshot);

class product_cache {
  public:
    template <class P, class Builder>
    std::shared_ptr<const P> get_or_build(product_key key, std::span<const block_key> inputs, const version& snapshot,
                                          Builder&& builder) {
        const uint64_t generation = product_generation(inputs, snapshot);
        const auto cache_key = std::pair{key, std::type_index(typeid(P))};
        const auto same_inputs = [&](const auto& row) {
            return row.owner == snapshot.owner_ && std::ranges::equal(row.inputs, inputs);
        };
        const auto hit = [&](const auto& row) { return same_inputs(row) && row.generation == generation; };

        {
            std::scoped_lock lock(mutex_);
            const auto found = products_.find(cache_key);
            if (found != products_.end() && hit(found->second))
                return std::static_pointer_cast<const P>(found->second.value);
        }

        std::shared_ptr<const P> value = std::invoke(std::forward<Builder>(builder), snapshot);
        cached_product candidate{snapshot.owner_, {inputs.begin(), inputs.end()}, generation, value};
        {
            std::scoped_lock lock(mutex_);
            const auto [found, inserted] = products_.try_emplace(cache_key, std::move(candidate));
            if (!inserted) {
                auto& current = found->second;
                if (hit(current))
                    return std::static_pointer_cast<const P>(current.value);
                if (!same_inputs(current) || current.generation < generation)
                    std::swap(current, candidate);
            }
        }
        return value;
    }

  private:
    struct cached_product {
        std::shared_ptr<const version::lineage> owner;
        std::vector<block_key> inputs;
        uint64_t generation;
        std::shared_ptr<const void> value;
    };

    std::mutex mutex_;
    std::map<std::pair<product_key, std::type_index>, cached_product> products_;
};

} // namespace khaoz::worlddata
