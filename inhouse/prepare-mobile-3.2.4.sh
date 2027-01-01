#!/usr/bin/env bash
# Compatibility entry point for older Inhouse checkouts.
set -euo pipefail
exec bash "$(dirname "$0")/prepare-mobile.sh"
