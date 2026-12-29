FROM ubuntu:24.04@sha256:9a04f13b3f80ef056361e30868593b1cfd2279fe19e4081cb93a90bf56819d6a
ARG DOMAINS
ARG CC
ARG CLANG_RUNTIME_PACKAGE
ARG CLANG_FORMAT_PACKAGE
ARG CLANG_TIDY_PACKAGE
COPY scripts/install-linux-build-packages.sh /tmp/khaoz-native/scripts/
COPY ci/linux-lint-packages/ /tmp/khaoz-native/ci/linux-lint-packages/
RUN --mount=type=bind,from=host-ca,source=ca-certificates.crt,target=/run/bootstrap-ca.crt \
    printf 'Acquire::Retries "10";\n' > /etc/apt/apt.conf.d/80-khaoz-retries \
    && sed -i 's|^URIs: .*|URIs: https://snapshot.ubuntu.com/ubuntu/20261129T000000Z/|' /etc/apt/sources.list.d/ubuntu.sources \
    && apt-get -o Acquire::https::CaInfo=/run/bootstrap-ca.crt -o Acquire::Check-Valid-Until=false update \
    && DEBIAN_FRONTEND=noninteractive apt-get -o Acquire::https::CaInfo=/run/bootstrap-ca.crt \
        install -y --no-install-recommends ca-certificates ccache "$CC" g++ git "$CLANG_RUNTIME_PACKAGE" python3-venv \
    && DEBIAN_FRONTEND=noninteractive bash /tmp/khaoz-native/scripts/install-linux-build-packages.sh "$DOMAINS" ubuntu \
    && python3 -m venv /opt/native-tools \
    && /opt/native-tools/bin/pip install --no-deps "$CLANG_FORMAT_PACKAGE" "$CLANG_TIDY_PACKAGE" \
    && if command -v pkgconf >/dev/null; then \
        install -D -m 0755 "$(command -v pkgconf)" /opt/native-tools/pkg-config-fixture/pkgconf; \
    fi \
    && rm -f /usr/bin/pkg-config /usr/bin/pkgconf
ENV PATH="/opt/native-tools/bin:${PATH}"
