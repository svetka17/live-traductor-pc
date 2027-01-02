"""Synthetic MT baseline. No network or model installation. Use with locally prepared CLI."""
import json
from pathlib import Path
import subprocess
import sys
from fixtures import ES, EN


def fixture(folder, lang):
    text = (folder / ("baseline-" + lang + ".txt")).read_text(encoding="utf8")
    assert text.splitlines() == [row[0]+"." for row in (ES if lang=="es" else EN)]
    return text


def measure(exe, lang, wav=None):
    text = fixture(Path(__file__).parent, lang) if not wav else None
    cmd = [exe, "--opus", "--pair", lang+"-ru"]
    cmd += ["--quiet", "--replay", wav] if wav else ["--session"]
    result = subprocess.run(cmd, input=text, encoding="utf8", capture_output=True, timeout=600)
    if result.returncode:
        raise SystemExit(f"CLI exit {result.returncode}. Check the local OPUS profile and Base for WAV.")
    def entries(key):
        return [json.loads(line[len(key):]) for line in result.stderr.splitlines() if line.startswith(key)]
    rows = entries("mt_json=")
    summary, = entries("mt_summary_json=")
    assert summary["schema"] == "LiveTraductor/2"
    settings = summary["translation_settings"]
    assert settings["beam_size"] == 1 and settings["kv_cache_actually_used"] is False
    assert rows and (wav or len(rows) == len(text.splitlines()))
    for row in rows:
        m = row["translation_metrics"]
        assert m["status"] == "ok" and m["finish_reason"] == "eos"
        assert m["decoder_iterations"] == m["output_tokens"] + 1
        assert 0 <= m["unknown_tokens"] < m["input_tokens"]
        assert 0 <= m["ttft_ms"] <= m["total_translation_ms"]
    s = summary["translation_summary"]
    assert len(rows) == s["successes"] == s["ttft_ms"]["n"]
    assert s["output_tokens"] == sum(r["translation_metrics"]["output_tokens"] for r in rows)
    print(lang, "wav" if wav else "text", json.dumps(summary, ensure_ascii=False), flush=True)


if __name__ == "__main__":
    if sys.argv[1] == "--check-fixtures":
        for code in ("es", "en"):
            fixture(Path(sys.argv[2]), code)
        print("PASS MT baseline texts match synthetic WAV scripts")
    else:
        for code in ("es", "en"):
            cli = Path(sys.argv[1]).resolve(strict=True)
            measure(cli, code)
            if len(sys.argv) > 2:
                measure(cli, code, Path(sys.argv[2]) / ("stream-es.wav" if code == "es" else "stream.wav"))
