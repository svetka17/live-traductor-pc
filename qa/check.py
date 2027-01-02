"""Exercise the published executable with synthetic data only. No test framework required."""
from pathlib import Path
import subprocess
import sys
import tempfile
import wave

exe = Path(sys.argv[1]).resolve(strict=True)


def run(*args, expected=0, stdin=None):
    result = subprocess.run([exe, *args], input=stdin, text=True, encoding="utf-8",
                            capture_output=True, timeout=600)
    print(args[:1], result.returncode, result.stderr.strip())
    assert result.returncode == expected
    assert "Buenos" not in result.stderr and "Добро" not in result.stderr
    return result.stdout.strip()


def write_wave(file, rate, samples):
    with wave.open(str(file), "wb") as stream:
        stream.setparams((1, 2, rate, 0, "NONE", ""))
        stream.writeframes(samples)


help_text = run("--help")
assert "--wav" in help_text and "mt_summary_json" in help_text
assert not run("--asr-worker", "ggml-base.en.bin", "es", expected=2, stdin="")
assert not run("--asr-worker", "ggml-tiny.en.bin", "ru", expected=2, stdin="")
assert not run("--tiny-en", "--pair", "es-ru", "--connected", "--replay", "missing.wav", expected=2)
assert not run("--asr-worker", "ggml-small.en-q5_1.bin", "es", expected=2, stdin="")
assert not run("--small-en-hy", "--pair", "ru-es", "--session", expected=2, stdin="")
assert not run("--small", "--pair", "en-es", "--session", expected=2, stdin="")
assert "--kv" in help_text
assert not run("--hy", "--kv", "--session", expected=2, stdin="")
assert not run("--opus", "--kv", "--wav-session", "--transcribe", expected=2, stdin="")
if not (exe.parent / "models").exists():
    for language in ("es-ru", "en-ru"):
        assert not run("--opus", "--pair", language, "--kv", "--session", expected=2, stdin="")
assert not run("--text", " ", expected=2)
assert not run("--text", "Buenos", "--repeat", "0", expected=2)
assert not run("--wav", "nonexistent-file.wav", expected=1)
with tempfile.TemporaryDirectory() as folder:
    file = Path(folder) / "Тест тишины.wav"
    write_wave(file, 16000, bytes(32000))
    assert not run("--wav", file)
    write_wave(file, 8000, bytes(16000))
    assert not run("--wav", file, expected=2)
    write_wave(file, 16000, bytes(960002))
    assert not run("--wav", file, expected=2)
    file.write_bytes(file.read_bytes()[:64])
    assert not run("--wav", file, expected=2)
    if not (exe.parent / "models").exists():
        assert not run("--text", "Buenos días", expected=2)
        write_wave(file, 16000, b"\x00\x40" * 16000)
        assert not run("--wav", file, expected=2)
        # Simulate a broken manual installation. Never touch existing models.
        models = exe.parent / "models"
        models.mkdir()
        broken = models / "ggml-base.bin"
        try:
            broken.write_bytes(b"partial")
            assert not run("--wav", file, "--transcribe", expected=2)
        finally:
            broken.unlink(missing_ok=True)
            models.rmdir()

if len(sys.argv) > 2:
    fixture = Path(sys.argv[2]).resolve(strict=True)
    text = run(stdin="Buenos días. La reunión empieza a las diez.\n")
    print(text)
    assert "RU  " in text and ("десять" in text.lower() or "10" in text)
    only = run("--wav", fixture, "--transcribe")
    print(only)
    assert only.startswith("ES  ") and "RU  " not in only
    both = run("--wav", fixture, "--repeat", "2")
    print(both)
    assert both.count("ES  ") == both.count("RU  ") == 2
    assert "reunión" in both.lower() and any("а" <= c <= "я" for c in both.lower())
    if not ("десять" in both.lower() or "10" in both):
        print("QUALITY WARNING: check the time in the WAV translation")

if len(sys.argv) > 3:
    greeting = run("--wav", Path(sys.argv[3]).resolve(strict=True))
    print(greeting)
    assert "gracias" in greeting.lower() and "спасибо" in greeting.lower()
