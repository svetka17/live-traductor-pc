"""Deterministic synthetic stream. Only use this harness with the generated fixture."""
from meaning import check
from fixtures import EN as parts, make
from pathlib import Path
import re, subprocess, sys, statistics

seconds = make(sys.argv[1], "en")

def tokens(s):
    return re.findall(r"[a-z0-9]+",s.lower().replace("17","seventeen").replace("7","seven"))

ref = tokens(" ".join(p[0] for p in parts))
def errors(hyp):
    # Levenshtein distance with substitution, deletion and insertion counts.
    row = [(j,0,0,j) for j in range(len(hyp)+1)]
    for i,a in enumerate(ref,1):
        nxt=[(i,0,i,0)]
        for j,b in enumerate(hyp,1):
            d,s,l,r=row[j-1]
            v,w,x,y=row[j]
            m,n,o,p=nxt[-1]
            nxt.append(min((d+(a!=b),s+(a!=b),l,r),(v+1,w,x+1,y),(m+1,n,o,p+1)))
        row=nxt
    return row[-1]

print('fixture',seconds,'words',len(ref),flush=True)
if len(sys.argv)<3: sys.exit()
exe=Path(sys.argv[2]).resolve(strict=True)
for profile,flags in [('--opus',[]),('--opus',['--quiet']),('--base-en',['--quiet']),('--tiny-en',['--quiet'])]:
    p=subprocess.run([exe,profile,'--pair','en-ru',*flags,'--paced',sys.argv[1]],text=True,
                     encoding='utf8',capture_output=True,timeout=450)
    print(p.stdout,p.stderr,flush=True)
    assert p.returncode==0
    text=' '.join(x[4:] for x in p.stdout.splitlines() if x.startswith('EN  '))
    d,s,l,r=errors(tokens(text))
    latency=list(map(int,re.findall(r'final_age_ms=(\d+)',p.stderr)))
    work=sum(
        map(int,re.findall(r'\b(?:asr_ms|mt_ms)=(\d+)',p.stderr)))
    assert latency and 'dropped=0 ' in p.stderr and len(latency)>=3
    assert "do not delete" not in p.stderr.lower()
    ru=" ".join(x[4:] for x in p.stdout.splitlines() if x.startswith("RU  "))
    if profile=="--opus" and flags:
        assert "not" in tokens(text) and len(ref)-s-l >= 39
    check(profile+str(flags)+" ASR", "en", text)
    check(profile+str(flags)+" RU", "en", ru, True)
    print("MT digits",re.findall(r"\b[0-9]+\b",ru),"negative","не" in ru.lower().split())
    print('QA',profile,flags,'WER',round(d/len(ref),3),'S/D/I',s,l,r,'retained',len(ref)-s-l,
          'numbers',sum(x in tokens(text) for x in ['seven','seventeen']),'negation','not' in tokens(text),
          'RTF',round(work/1000/seconds,3),'median_ms',statistics.median(latency),'max_ms',max(latency),flush=True)
