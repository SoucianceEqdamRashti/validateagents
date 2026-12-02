#!/usr/bin/env bash
set -euo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
test -s "$here/primary/measurement.json"

python3 -B "$here/bootstrap-native.py" recover-outer-blocks
python3 -B "$here/bootstrap-native.py" recover-inner-blocks
