"""Developer benchmark. Only the two generated fixtures may be used here."""
from pathlib import Path
import re, statistics, subprocess, sys, wave
from fixtures import EN, ES
from meaning import check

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
        if linked:
            if lang=='es':
                lines = [' '.join(lines[:2]), *lines[2:]]
            else:
                lines = [' '.join(lines[:4]),' '.join(lines[4:6]),lines[6]]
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
        if lang=='es':
            assert values("cuts")==[0 if linked else 1]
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
        for connected in [False,True]:
            run(language,engine,connected,False)
            # The plain English OPUS WAV is already covered by continuous.py.
            if (language,engine,connected)!=('en','--opus',False):
                run(language,engine,connected,True)
print("REVIEW",len(issues),"semantic flags", sorted(set(issues)))
if '--strict' in sys.argv and issues:
    raise SystemExit(1)
