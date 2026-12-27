#!/bin/sh
# Dumpster Co-op for Linux and Steam Deck. See installer/install.py for what it does.
if ! command -v python3 >/dev/null 2>&1; then
  echo "Python 3 is needed. Install it first:"
  echo "  Debian, Ubuntu, Mint:  sudo apt install python3"
  echo "  Fedora:                sudo dnf install python3"
  echo "  Arch:                  sudo pacman -S python"
  exit 1
fi
exec python3 -I "$(dirname "$(readlink -f "$0")")/installer/install.py" "$@"
