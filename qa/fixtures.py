"""Synthetic speech only. Offsets in samples before trailing silence."""
from array import array
from pathlib import Path
import subprocess, sys, tempfile, wave

EN = [
    ("Open the database", .85, 560),
    ("Do not delete the backup", .012, 600),
    ("No", .85, 520),
    ("We use SQL Server and Python to process the data", .85, 210),
    ("The system checks every message before sending it to the server", .85, 190),
    ("Check the network connection and restart the service", .85, 530),
    ("There are seventeen files and seven users", .85, 500),
]
ES = [
    ("Ana creó una copia de seguridad", .85, 520),
    ("Después la guardó en el servidor", .85, 900),
    ("No borres la copia", .027, 950),
    ("Por eso usamos SQL Server y Python para comprobar que los diecisiete archivos de los siete usuarios siguen disponibles antes de trasladar la información al nuevo servidor de la empresa sin perder ninguno de los documentos originales", .85, 550),
]

def make(path, language, clear=False):
    parts = ES if language == 'es' else EN
    if clear:
        assert language == "es"
        chunks = [row[0] for row in ES[:3]] + [
            "Por eso usamos SQL Server y Python",
            "para comprobar que los diecisiete archivos de los siete usuarios",
            "siguen disponibles antes de trasladar la información",
            "al nuevo servidor de la empresa",
            "sin perder ninguno de los documentos originales"]
        assert " ".join(chunks) == " ".join(row[0] for row in ES)
        parts = [(text, .8, 500) for text in chunks]
    pcm = array('h')
    with tempfile.TemporaryDirectory() as tmp:
        for i, (text, amplitude, pause) in enumerate(parts):
            name = Path(tmp) / f'{i}.wav'
            subprocess.run([sys.executable, str(Path(__file__).with_name('synthesize.py')), str(name),
                            *(['--clear'] if clear else []), *(['--english'] if language=='en' else []),'--fixture',text], check=True)
            with wave.open(str(name)) as source:
                buf = array('h',source.readframes(source.getnframes()))
            voice = [k for k,v in enumerate(buf) if abs(v)>200]
            buf = buf[max(0,voice[0]-200):voice[-1]+200]
            if not clear and language == 'es' and i == len(parts)-1:
                # Limit sustained near-silence in this stress sentence. Do not
                # insert additional words, pad with noise or alter consonants.
                out = array('h')
                quiet = 0
                for k in range(0,len(buf),160):
                    block = buf[k:k+160]
                    quiet = quiet+1 if max(map(abs,block)) < 120 else 0
                    if quiet <= 6:
                        out.extend(block)
                buf = out
                assert len(buf)>12*16000, len(buf)
            print('part', i+1, 'start',len(pcm), 'end',len(pcm)+len(buf),flush=True)
            gain = 32767 * amplitude / max(map(abs,buf))
            pcm.extend(round(x*gain) for x in buf)
            pcm.extend([0] * (16*pause))
    assert len(pcm) < 480000
    with wave.open(str(path), 'wb') as dest:
        dest.setparams((1,2,16000,0,'NONE',''))
        dest.writeframes(pcm.tobytes())
    return len(pcm)/16000


if __name__ == '__main__':
    print('duration', make(sys.argv[1],sys.argv[2], '--clear' in sys.argv))
