#pragma once

#include <doctest/doctest.h>

#include <memory>

// MSVC's standard library cannot stream a shared_ptr through doctest's stringifier, so failures print the address.
template <class T> struct doctest::StringMaker<std::shared_ptr<T>> {
    static doctest::String convert(const std::shared_ptr<T>& value) {
        return value ? doctest::toString(static_cast<const void*>(value.get())) : doctest::String("nullptr");
    }
};
