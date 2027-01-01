"""Developer benchmark. Only the two generated fixtures may be used here."""
from pathlib import Path
import re, statistics, subprocess, sys, wave
from fixtures import EN, ES
from meaning import check, defects

exe = Path(sys.argv[1]).resolve(strict=True)
directory = Path(sys.argv[2])
issues = []


def run(lang, profile, linked, audio):
    tag = f"{lang} {profile} {'linked' if linked else 'fast'} {'wav' if audio else 'ref'}"
    args = [exe, profile, '--pair',lang+'-ru','--quiet']
    if linked:
        args.append('--connected')
    if audio:
        path = directory / ('stream-es.wav' if lang=='es' else 'stream.wav')
        args.extend(['--paced',path])
        data = None
    else:
        args.append('--session')
        # Exact source phrases bypass acoustic segmentation and Whisper.
        lines = [row[0]+'.' for row in (ES if lang=='es' else EN)]
        data = '\n'.join(lines)+'\n'
    p = subprocess.run(args,input=data,encoding='utf8',capture_output=True,timeout=360)
    print(tag,p.stdout,p.stderr,flush=True)
    assert p.returncode == 0 and f"source_lang={lang}" in p.stderr
    assert "Ana creó" not in p.stderr and "database" not in p.stderr.lower()
    def values(k):
        return [int(x) for x in re.findall(r'\b'+k+r'=(\d+)',p.stderr)]
    def med(k):
        return statistics.median(values(k)) if values(k) else '-'
    def extract(prefix):
        return [s[4:] for s in p.stdout.splitlines() if s.startswith(prefix+'  ')]
    source, target = extract(lang.upper()), extract('RU')
    assert len(source)==len(target) and source and all(target)
    if audio:
        with wave.open(str(path)) as wav:
            count = wav.getnframes()
        assert values('received')==[count] and values('dropped')==[0]
        assert count+sum(values('padded')) == sum(values('queued_samples')+values('outside')+values('short_samples'))
        starts,ends=values('from_sample'),values('to_sample')
        assert len(starts)==len(ends)==len(source)+sum(values('no_text'))
        assert all(a<b for a,b in zip(starts,ends)) and all(a>=b for a,b in zip(starts[1:],ends))
        assert sum(b-a for a,b in zip(starts,ends)) == sum(values('queued_samples'))
        assert all(b-a <= 96000 for a,b in zip(starts,ends))
        print("FIRST_BOUNDARY",tag,ends[0]/16000,flush=True)
        issues.extend(check(tag+' ASR',lang,' '.join(source)))
    else:
        assert len(source)==len(lines)
    issues.extend(check(tag+' RU',lang,' '.join(target),True))
    if len(set(target)) != len(target):
        issues.append('repeated_translation')
    print("BENCH",tag,"n",len(target),"ASR",med("asr_ms"),"MT",med("mt_ms"),
          "end",med("final_age_ms"),"max",max(values("final_age_ms"),default="-"),
          "queue",max(values("queue_ms"),default="-"),"MiB",max(values('peak_mib')),flush=True)


for language in ['es','en']:
    for engine in ['--opus','--hy']:
        for connected in ([False,True] if engine=="--hy" else [False]):
            run(language,engine,connected,False)
            # The plain English OPUS WAV is already covered by continuous.py.
            if (language,engine,connected)!=('en','--opus',False):
                run(language,engine,connected,True)
# Technical questions use new, fictional input. Human review still needed
# for pronouns and causal links, even if the checks below find no issues.
for lang, lines in [
    ("es", ["La cola de SQL Server recibe mensajes.", "¿Y si se llena?", "No borres los mensajes."]),
    ("en", ["The SQL Server queue receives messages.", "What if it fills up?", "Do not delete the messages."])
]:
    for profile in ("--opus","--hy"):
        for linked in ((False,True) if profile=="--hy" else (False,)):
            cmd = [exe,profile,"--pair",lang+"-ru"] + (["--connected"] if linked else []) + ["--session"]
            p = subprocess.run(cmd,input="\n".join(lines)+"\n",encoding="utf8",capture_output=True,timeout=240)
            ru = [s[4:] for s in p.stdout.splitlines() if s.startswith("RU  ")]
            print("QUESTION",lang,profile,linked,ru,flush=True)
            assert p.returncode==0 and len(ru)==3 and "SQL Server" not in p.stderr
            if ("sql server" not in ru[0].lower() or "?" not in ru[1] or ru[0].rstrip(".") in ru[1]
                or not re.search(r"не удал\w* (?:эти )?сообщени",ru[2].lower())):
                issues.append("technical_question")
# Isolate lexical vs numeric input and added location without prior context.
for profile in ("--opus", "--hy"):
    for text in ("There are seventeen files and seven users", "There are 17 files and 7 users."):
        p = subprocess.run([exe,profile,"--pair","en-ru","--session"],input=text+"\n",
                           encoding="utf8",capture_output=True,timeout=240,check=True)
        ru = [s[4:] for s in p.stdout.splitlines() if s.startswith("RU  ")]
        assert len(ru)==1 and ru[0] and text not in p.stderr
        flags = [x for x in defects("en",ru[0],True) if x in
                 ("files","users","extra_fact","repeat_files","repeat_users")]
        issues.extend(flags)
        print("REFERENCE",profile,text,ru[0],flags,flush=True)
print("REVIEW",len(issues),"semantic flags", sorted(set(issues)))
if '--strict' in sys.argv and issues:
    raise SystemExit(1)
