"""Offline STT. Receive one WAV via stdin and return UTF-8 text."""
import ctypes
import io
import sys

from faster_whisper import WhisperModel

model = WhisperModel(sys.argv[1], device="cpu", compute_type="int8", local_files_only=True)
segments, _ = model.transcribe(io.BytesIO(sys.stdin.buffer.read()), language=sys.argv[2], vad_filter=True)
text = "".join(segment.text for segment in segments).strip()
# Whisper can mix scripts. Chinese dialogue and memory rules expect simplified text.
if text and sys.argv[2] == "zh" and sys.platform == "win32":
    convert = ctypes.windll.kernel32.LCMapStringEx
    simplified = 0x02000000  # LCMAP_SIMPLIFIED_CHINESE
    size = convert("zh-CN", simplified, text, -1, None, 0, None, None, 0)
    if size:
        result = ctypes.create_unicode_buffer(size)
        if convert("zh-CN", simplified, text, -1, result, size, None, None, 0):
            text = result.value
sys.stdout.buffer.write(text.encode("utf-8"))
