ARG BASE_IMAGE
FROM ${BASE_IMAGE}
ARG DOMAINS
ENV PATH="/root/.local/bin:${PATH}"
# dnf only drops a mirror below 1000 bytes per second by default, so set a floor that catches slow mirrors.
# It lives here because the sanitizer image copies the shared install script and rebuilds on any edit to it.
RUN [ "$(grep '^\[' /etc/dnf/dnf.conf | tail -n 1)" = '[main]' ] \
    && printf 'minrate=150000\ntimeout=15\n' >> /etc/dnf/dnf.conf
COPY scripts/install-linux-build-packages.sh /tmp/khaoz-native/scripts/
COPY ci/linux-packages/ /tmp/khaoz-native/ci/linux-packages/
RUN bash /tmp/khaoz-native/scripts/install-linux-build-packages.sh "$DOMAINS"
