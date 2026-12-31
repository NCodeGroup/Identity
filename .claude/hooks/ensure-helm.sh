#!/usr/bin/env bash
# Copyright © NCode Group
# SPDX-License-Identifier: Apache-2.0
#
# ensure-helm.sh - make Helm available in a Claude Code cloud session.
#
# The charts under charts/ are linted and rendered with `helm`, and a cloud session's container doesn't have it, so a
# change to a chart could be checked only by the Host chart and Directory chart workflows. session-start.sh in this
# folder runs this file, from the SessionStart hook in .claude/settings.json (project-template ADR-0017).
#
# It does nothing outside a cloud session (CLAUDE_CODE_REMOTE is not "true") and nothing when helm is already on the
# PATH. Otherwise, on Linux x86_64 it installs the pinned release to /usr/local/bin from get.helm.sh, after checking its
# SHA-256. Any other system, or any failure, prints one line and exits 0: the hook never blocks a session.
#
# To move to a newer Helm, change HELM_VERSION, and HELM_SHA256 to the value in
# https://get.helm.sh/helm-<version>-linux-amd64.tar.gz.sha256sum

[ "${CLAUDE_CODE_REMOTE:-}" = "true" ] || exit 0
command -v helm >/dev/null 2>&1 && exit 0

HELM_VERSION=v4.3.3
HELM_SHA256=6cdf79e68da335e67f615c89c9ff090ff4733dbfef5ee8fd5f93ffbdd7460656

if [ "$(uname -s):$(uname -m)" != "Linux:x86_64" ]; then
    echo "ensure-helm: helm is missing and this system ($(uname -s), $(uname -m)) has no pinned release; install Helm to check the charts."
    exit 0
fi

sudo=
if [ "$(id -u)" != 0 ]; then
    command -v sudo >/dev/null 2>&1 && sudo="sudo -n" || {
        echo "ensure-helm: helm is missing and this session is not root and has no sudo."
        exit 0
    }
fi

dir=$(mktemp -d) || exit 0
file="helm-${HELM_VERSION}-linux-amd64.tar.gz"
curl -fsS -m 120 -o "$dir/$file" "https://get.helm.sh/$file" &&
    echo "$HELM_SHA256  $dir/$file" | sha256sum -c - >/dev/null &&
    tar -xzf "$dir/$file" -C "$dir" linux-amd64/helm &&
    $sudo install -m 0755 "$dir/linux-amd64/helm" /usr/local/bin/helm &&
    echo "ensure-helm: installed Helm $HELM_VERSION" ||
    echo "ensure-helm: installing Helm failed; the charts' checks need helm."
rm -rf "$dir"
exit 0
