FROM rabbitmq:4.4.0-management@sha256:af6f50d38098d8bd52fef7f3fa85015dd8b2bf6def58e995bf584ae9ba0f6407
USER root
# Patch Ubuntu APT, GNU C Library, and shadow packages in the pinned base.
# The entrypoint runs rabbitmq-server directly. Drop Ubuntu's unused Pebble binary (CVE-2026-97054).
RUN sed -i 's|http://|https://|g' /etc/apt/sources.list.d/ubuntu.sources \
    && apt-get update \
    && apt-get install -y --no-install-recommends --only-upgrade \
       apt libapt-pkg7.0 libc-bin libc-gconv-modules-extra libc6 login.defs passwd \
    && dpkg --compare-versions "$(dpkg-query -W -f='${Version}' apt)" ge 3.2.1ubuntu0.1 \
    && dpkg --compare-versions "$(dpkg-query -W -f='${Version}' libapt-pkg7.0)" ge 3.2.1ubuntu0.1 \
    && dpkg --compare-versions "$(dpkg-query -W -f='${Version}' libc6)" ge 2.43-2ubuntu2.8 \
    && dpkg --compare-versions "$(dpkg-query -W -f='${Version}' login.defs)" ge 1:4.17.4-2ubuntu3.2 \
    && dpkg --compare-versions "$(dpkg-query -W -f='${Version}' passwd)" ge 1:4.17.4-2ubuntu3.2 \
    && rm -rf /var/lib/apt/lists/* \
    && rm -f /usr/bin/pebble
USER rabbitmq
