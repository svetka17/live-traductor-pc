"""Use only synthetic fixtures here. No microphone or loopback access."""
from pathlib import Path
import subprocess
import sys

app = Path(sys.argv[1]).resolve(strict=True)
wav = Path(sys.argv[2]).resolve(strict=True)


def check(*args, stdin="", count=1):
    p = subprocess.run([app, *args], input=stdin, encoding="utf-8", capture_output=True, timeout=600)
    print(p.stderr)
    assert p.returncode == 0
    assert p.stderr.count("ready=1") == p.stderr.count("mt_load_ms=") == 1
    assert p.stdout.count("ES  ") == p.stdout.count("RU  ") == count
    assert "Buenos" not in p.stderr and "Добро" not in p.stderr
    return p.stdout.lower()


result = check("--opus", "--session", count=2,
               stdin="Buenos días. La reunión empieza a las diez.\nMuchas gracias por la invitación.\n")
assert ("10" in result or "десять" in result) and "спасибо" in result
replay = check("--tiny", "--replay", wav)
assert "replay #1" in replay and "gracias" in replay and "спасибо" in replay
