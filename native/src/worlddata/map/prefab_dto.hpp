#pragma once

#include "prefab_input.hpp"

#include <cstdint>
#include <functional>
#include <tuple>
#include <type_traits>

namespace khaoz::worlddata::map::prefab_wire {

struct dto_reading {
    const fp::FpScope& scope;
    texts& strings;
};

enum class omit_member : std::uint8_t { never, absent, empty, default_value };

template <typename Record, typename Value> struct dto_field {
    std::string_view name;
    Value Record::* value;
    bool required = true;
    omit_member omit = omit_member::never;
    std::string_view (*read_text)(const json_value&, std::string_view) = nullptr;
    void (*write_value)(form_writer&, const std::type_identity_t<Value>&) = nullptr;
    bool deferred = false;
};

template <typename T> struct dto;
template <typename T> struct converter;

template <typename T> struct optional_item {};
template <typename T> struct optional_item<std::optional<T>> {
    using type = T;
};
template <typename T> struct list_item {};
template <typename T> struct list_item<std::vector<T>> {
    using type = T;
};

template <typename Tuple, typename Visit> void each_field(const Tuple& fields, Visit visit) {
    std::apply([&](const auto&... field) { (visit(field), ...); }, fields);
}

template <typename T> void require_dto(const json_value& value, std::string_view path) {
    if constexpr (requires { typename optional_item<T>::type; }) {
        if (value.kind() != json_kind::null)
            require_dto<typename optional_item<T>::type>(value, path);
    } else if constexpr (requires { typename list_item<T>::type; }) {
        value.for_each_element([&](std::size_t index, const json_value& item) {
            require_dto<typename list_item<T>::type>(item, item_path(path, index));
        });
    } else if constexpr (requires { dto<T>::fields; }) {
        if (value.kind() != json_kind::object)
            return;
        constexpr auto names =
            std::apply([](const auto&... field) { return std::array{field.name...}; }, dto<T>::fields);
        const object_fields submitted(value, names);
        std::size_t index = 0;
        each_field(dto<T>::fields, [&]<typename Field>(const Field& field) {
            if (field.required)
                submitted.require(index, path);
            if (submitted.has(index))
                require_dto<std::remove_cvref_t<decltype(std::declval<T>().*field.value)>>(
                    submitted[index], member_path(path, field.name));
            ++index;
        });
    } else if constexpr (requires { converter<T>::require(value, path); }) {
        converter<T>::require(value, path);
    }
}

template <typename T> T read_dto(dto_reading& reading, const json_value& value, std::string_view path);

template <typename T, typename Value>
Value read_dto_field(dto_reading& reading, const json_value& value, std::string_view path,
                     const dto_field<T, Value>& field) {
    if constexpr (std::is_same_v<Value, std::string_view> || std::is_same_v<Value, std::optional<std::string_view>>) {
        if (field.read_text != nullptr && value.kind() != json_kind::null)
            return field.read_text(value, path);
    }
    return read_dto<Value>(reading, value, path);
}

template <typename T> T read_dto(dto_reading& reading, const json_value& value, std::string_view path) {
    if constexpr (requires { converter<T>::read(reading, value, path); }) {
        return converter<T>::read(reading, value, path);
    } else if constexpr (requires { typename optional_item<T>::type; }) {
        if (value.kind() == json_kind::null)
            return std::nullopt;
        return read_dto<typename optional_item<T>::type>(reading, value, path);
    } else if constexpr (requires { typename list_item<T>::type; }) {
        return list(value, path, [&](const auto& child, std::string_view at) {
            return read_dto<typename list_item<T>::type>(reading, child, at);
        });
    } else if constexpr (std::is_same_v<T, std::string_view>) {
        return text(reading.strings, value, path);
    } else if constexpr (std::is_same_v<T, bool>) {
        check_kind(value, json_kind::boolean, path);
        return value.boolean();
    } else if constexpr (std::is_integral_v<T>) {
        return integer<T>(value, path);
    } else if constexpr (std::is_floating_point_v<T>) {
        return number<T>(reading.scope, value, path);
    } else {
        T row{};
        bool pending = false;
        const auto pass = [&](bool deferred) {
            read_fields(value, path, [&](std::string_view name, const json_value& child, std::string_view at) {
                bool known = false;
                each_field(dto<T>::fields, [&](const auto& field) {
                    if (name == field.name) {
                        if (field.deferred == deferred)
                            row.*field.value = read_dto_field(reading, child, at, field);
                        else if (field.deferred)
                            pending = true;
                        known = true;
                    }
                });
                return known;
            });
        };
        pass(false);
        if (pending)
            pass(true);
        return row;
    }
}

template <typename T> bool omit_dto_member(const T& value, omit_member omit) {
    if constexpr (requires { typename optional_item<T>::type; })
        return omit == omit_member::absent && !value;
    else if constexpr (requires { typename list_item<T>::type; })
        return omit == omit_member::empty && value.empty();
    else if constexpr (std::is_integral_v<T>)
        return omit == omit_member::default_value && value == 0;
    else
        return false;
}

template <typename T> void write_dto(form_writer& out, const T& value);

template <typename T>
void append_dto_members(form_writer& out, const T& value, std::vector<form_writer::member>& members) {
    each_field(dto<T>::fields, [&](const auto& field) {
        const auto& child = value.*field.value;
        if (!omit_dto_member(child, field.omit))
            members.push_back({field.name, [&out, &field, &child] {
                                   field.write_value != nullptr ? field.write_value(out, child) : write_dto(out, child);
                               }});
    });
}

template <typename T> void write_dto(form_writer& out, const T& value) {
    if constexpr (requires { converter<T>::write(out, value); }) {
        converter<T>::write(out, value);
    } else if constexpr (requires { typename optional_item<T>::type; }) {
        value ? write_dto(out, *value) : out.null();
    } else if constexpr (requires { typename list_item<T>::type; }) {
        out.array([&] {
            for (const auto& item : value)
                write_dto(out, item);
        });
    } else if constexpr (std::is_same_v<T, std::string_view>) {
        out.text(value);
    } else if constexpr (std::is_same_v<T, bool>) {
        out.boolean(value);
    } else if constexpr (std::is_integral_v<T>) {
        out.integer(value);
    } else if constexpr (std::is_floating_point_v<T>) {
        out.number(value);
    } else {
        if constexpr (requires { dto<T>::before_write(out); })
            dto<T>::before_write(out);
        std::vector<form_writer::member> members;
        members.reserve(std::tuple_size_v<decltype(dto<T>::fields)>);
        append_dto_members(out, value, members);
        out.object(std::move(members));
    }
}

template <typename T, auto Key> void write_dto_sorted(form_writer& out, const std::vector<T>& values) {
    write_sorted(out, std::span(values), Key, [&](const T& value) { write_dto(out, value); });
}

inline constexpr auto by_id = [](const auto& row) { return std::array{row.id}; };

} // namespace khaoz::worlddata::map::prefab_wire
