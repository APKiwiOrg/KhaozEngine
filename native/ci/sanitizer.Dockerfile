FROM ubuntu:24.04@sha256:9a04f13b3f80ef056361e30868593b1cfd2279fe19e4081cb93a90bf56819d6a
RUN --mount=type=bind,from=host-ca,source=ca-certificates.crt,target=/run/bootstrap-ca.crt \
    sed -i 's|^URIs: .*|URIs: https://snapshot.ubuntu.com/ubuntu/20261129T000000Z/|' /etc/apt/sources.list.d/ubuntu.sources \
    && apt-get -o Acquire::https::CaInfo=/run/bootstrap-ca.crt -o Acquire::Check-Valid-Until=false update \
    && DEBIAN_FRONTEND=noninteractive apt-get -o Acquire::https::CaInfo=/run/bootstrap-ca.crt \
        install -y --no-install-recommends ca-certificates clang-18 cmake g++ git libclang-rt-18-dev ninja-build \
        pkgconf python3-venv zlib1g-dev libwayland-bin libwayland-dev libegl-dev libxkbcommon-dev libdbus-1-dev \
        libudev-dev libx11-dev libxcursor-dev libxext-dev libxfixes-dev libxi-dev libxrandr-dev libxrender-dev \
        libxss-dev libxtst-dev \
    && python3 -m venv /opt/native-tools \
    && /opt/native-tools/bin/pip install --no-deps clang-format==23.1.5 clang-tidy==23.1.4 \
    && mkdir /opt/native-tools/pkg-config-fixture \
    && install -m 0755 "$(command -v pkgconf)" /opt/native-tools/pkg-config-fixture/pkgconf \
    && rm -f /usr/bin/pkg-config /usr/bin/pkgconf
ENV PATH="/opt/native-tools/bin:${PATH}"
