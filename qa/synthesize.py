"""Developer-only synthetic fixture. Install espeakng-loader==0.2.4 and ffmpeg or imageio-ffmpeg."""
import ctypes as c
import shutil
import subprocess
import sys

import espeakng_loader

engine = espeakng_loader.load_library()
rate = engine.espeak_Initialize(2, 0, espeakng_loader.get_data_path().encode(), 0)
if rate <= 0 or engine.espeak_SetVoiceByName(b"en-us" if "--english" in sys.argv else b"es") != 0:
    raise RuntimeError("Requested voice unavailable")
engine.espeak_SetParameter(1, 132 if "--clear" in sys.argv else 145, 0)
samples = bytearray()


@c.CFUNCTYPE(c.c_int, c.POINTER(c.c_short), c.c_int, c.c_void_p)
def collect(data, count, events):
    if data:
        samples.extend(c.string_at(data, 2 * count))
    return 0


engine.espeak_SetSynthCallback(collect)
phrase = "Buenos días. La reunión empieza a las diez"
if "--english" in sys.argv:
    phrase = "Thank you for the invitation"
elif "--greeting" in sys.argv:
    phrase = "Buenos días. Muchas gracias por la invitación"
elif "--short" not in sys.argv:
    phrase += " de la mañana"
if "--fixture" in sys.argv:
    phrase = sys.argv[sys.argv.index("--fixture") + 1]
text = (phrase + ".").encode()
if engine.espeak_Synth(text, len(text) + 1, 0, 1, 0, 1, None, None):
    raise RuntimeError("Synthesis failed")
engine.espeak_Terminate()
ffmpeg = shutil.which("ffmpeg")
if not ffmpeg:
    from imageio_ffmpeg import get_ffmpeg_exe
    ffmpeg = get_ffmpeg_exe()
subprocess.run([ffmpeg, "-v", "error", "-n", "-f", "s16le", "-ar", str(rate),
                "-i", "-", "-ar", "16000", "-ac", "1", sys.argv[1]], input=samples, check=True)
