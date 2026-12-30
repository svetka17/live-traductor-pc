"""Smoke-test all Hy-MT3 text directions. Review synthetic output for semantic errors."""
import itertools
from pathlib import Path
import subprocess
import sys

app = Path(sys.argv[1]).resolve(strict=True)
inputs = {"es": "Muchas gracias.", "en": "Thank you very much.", "ru": "Большое спасибо."}
for source, target in itertools.permutations(inputs, 2):
    pair = source + "-" + target
    result = subprocess.run([app, "--pair", pair, "--text", inputs[source]],
                            capture_output=True, encoding="utf-8", timeout=600)
    print(pair, result.stdout.strip(), result.stderr.strip(), flush=True)
    assert result.returncode == 0
    assert result.stdout.startswith(source.upper() + "  ")
    assert "\n" + target.upper() + "  " in result.stdout
    assert inputs[source] not in result.stderr
