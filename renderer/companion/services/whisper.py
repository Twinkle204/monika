"""Offline STT. Receive one WAV via stdin and return UTF-8 text."""
import io
import sys

from faster_whisper import WhisperModel

model = WhisperModel(sys.argv[1], device="cpu", compute_type="int8", local_files_only=True)
segments, _ = model.transcribe(io.BytesIO(sys.stdin.buffer.read()), language=sys.argv[2], vad_filter=True)
sys.stdout.buffer.write("".join(segment.text for segment in segments).strip().encode("utf-8"))
