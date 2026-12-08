# The help capture's runner image (0.43.0, Task 8): Playwright's Chromium, pinned by digest; the version matches @playwright/test in
# package.json. The scripts are mounted at /opt/capture/src, so ESM finds /opt/capture/node_modules.
FROM mcr.microsoft.com/playwright:v1.65.2-noble@sha256:d25b33f3d4d72b7cdc149823ebe8ced8df5d9cd2ceb543cfc92e1bfac071d2e5
RUN apt-get update \
 && apt-get install -y --no-install-recommends webp datefudge \
 && rm -rf /var/lib/apt/lists/*
# The image already carries the browsers; npm must not fetch them again.
ENV PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD=1
WORKDIR /opt/capture
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund
