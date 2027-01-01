"""Direct text checks. Local prepared CLI with OPUS EN and Hy, no Whisper required."""
from pathlib import Path
import subprocess, sys
from meaning import defects, vector_defects


def probes(exe):
    issues = []
    # Isolate lexical vs numeric input and added location without prior context.
    for profile in ("--opus", "--hy"):
        counts = ("There are seventeen files and seven users", "There are 17 files and 7 users.")
        vector = "The script loads the index, compares Word2Vec vectors and saves the result to a file."
        for text in (*counts, vector):
            p = subprocess.run([exe,profile,"--pair","en-ru","--session"],input=text+"\n",
                               encoding="utf8",capture_output=True,timeout=240,check=True)
            ru = [s[4:] for s in p.stdout.splitlines() if s.startswith("RU  ")]
            assert len(ru)==1 and ru[0] and text not in p.stderr
            flags = vector_defects(ru[0]) if text == vector else [x for x in defects("en",ru[0],True) if x in
                     ("files","users","extra_fact","repeat_files","repeat_users")]
            issues.extend(flags)
            print("REFERENCE",profile,text,ru[0],flags,flush=True)
    return issues


if __name__ == "__main__":
    if probes(Path(sys.argv[1]).resolve(strict=True)):
        raise SystemExit(1)
