#!/bin/sh
# Removes Dumpster Co-op. Your saves stay.
exec sh "$(dirname "$(readlink -f "$0")")/install.sh" --uninstall "$@"
