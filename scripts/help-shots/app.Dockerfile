# The help capture's app image (0.43.0, D16): the release image built from the repository's Dockerfile (help-shots.sh tags it
# cmx-help-app:base) plus libfaketime. The library is loaded only through LD_PRELOAD in scripts/help-shots/compose.yml.
ARG BASE
FROM ${BASE}
USER root
RUN apt-get update \
 && apt-get install -y --no-install-recommends libfaketime \
 && rm -rf /var/lib/apt/lists/* \
 && ln -sf "$(dpkg -L libfaketime | grep -m1 '/libfaketime\.so\.1$')" /usr/local/lib/libfaketime.so.1 \
 && test -e /usr/local/lib/libfaketime.so.1
USER $APP_UID
