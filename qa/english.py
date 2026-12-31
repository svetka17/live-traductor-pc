"""Compare identical synthetic input across CPU profiles. Do not use private recordings here."""
from pathlib import Path
from statistics import median
import re
import subprocess
import sys

exe, wav = (Path(s).resolve(strict=True) for s in sys.argv[1:3])

def execute(profile, mode, data):
    p = subprocess.run([exe, profile, "--pair", "en-ru", mode], input=data, encoding="utf-8",
                       capture_output=True, timeout=600)
    print(profile, p.stderr, p.stdout, flush=True)
    assert p.returncode == 0 and "ready=1" in p.stderr
    assert "thank" not in p.stderr.lower() and "спасибо" not in p.stderr.lower()
    return p

# Verify recovery even on a runner with a working Vulkan driver. Hide only
# the test CLI's Vulkan directory. The GUI package remains untouched.
if sys.argv[3:] == ["--test-missing-vulkan"]:
    backend = exe.parent / "runtimes" / "vulkan"
    held = backend.with_name("vulkan-held")
    backend.rename(held)
    try:
        p = subprocess.run([exe, "--asr-gpu", "--base-en", "--pair", "en-ru", "--replay", wav],
                           text=True, encoding="utf-8", capture_output=True, timeout=100)
        assert p.returncode == 0 and "asr_vulkan_failed=1 fallback=CPU" in p.stderr, p.stderr
        assert p.stdout.count("EN  ") == p.stdout.count("RU  ") == 1
        print("PASS Vulkan ASR unavailable, CPU produced one matching pair", flush=True)
    finally:
        held.rename(backend)

cases = [
    ("Thank you for the invitation.", ["спасибо", "приглашен"]),
    ("I did not send the documents.", ["не ", "документ"]),
    ("The meeting starts at 12:15.", ["12:15"]),
    ("The price is 17 dollars, not 70.", ["17", "не 70"]),
    ("We use SQL Server and SAP.", ["sql server", "sap"]),
]
p = execute("--opus", "--session", "".join(x + "\n" for x, _ in cases))
lines = [s.lower() for s in p.stdout.splitlines() if s.startswith("RU  ")]
for (_, expected), line in zip(cases, lines, strict=True):
    assert all(s in line for s in expected), (expected, line)

for profile in ("--hy", "--opus", "--tiny"):
    p = execute(profile, "--wav-session", (str(wav) + "\n") * 3)
    assert p.stdout.count("EN  ") == p.stdout.count("RU  ") == 3
    if "little" in p.stdout.lower() or "приглашен" not in p.stdout.lower():
        print("QUALITY WARNING: review invitation wording", profile)
    for metric in ("asr_ms", "mt_ms", "elapsed_ms"):
        values = re.findall(rf"\b{metric}=(\d+)", p.stderr)
        assert len(values) == 3
        print(profile, "median", metric, median(map(int, values)))
