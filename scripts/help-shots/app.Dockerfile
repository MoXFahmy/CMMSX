# The help capture's app image (0.43.0, D16): the release image built from the repository's Dockerfile (help-shots.sh tags it
# cmx-help-app:base) plus datefudge, which starts the app's clock at a fixed instant. the LD_PRELOAD clock library was dropped: its timed-wait
# interception breaks Microsoft.Data.SqlClient on .NET 10 (see the ledger ruling). Used only by scripts/help-shots/compose.yml.
ARG BASE
FROM ${BASE}
USER root
RUN apt-get update \
 && apt-get install -y --no-install-recommends datefudge \
 && rm -rf /var/lib/apt/lists/* \
 && test -x /usr/bin/datefudge
USER $APP_UID
