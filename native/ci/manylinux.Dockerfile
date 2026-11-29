ARG BASE_IMAGE
FROM ${BASE_IMAGE}
ARG DOMAINS
ENV PATH="/root/.local/bin:${PATH}"
COPY scripts/install-linux-build-packages.sh /tmp/khaoz-native/scripts/
COPY ci/linux-packages/ /tmp/khaoz-native/ci/linux-packages/
RUN bash /tmp/khaoz-native/scripts/install-linux-build-packages.sh "$DOMAINS" \
    && (command -v ninja >/dev/null || pipx install ninja==1.13.2)
