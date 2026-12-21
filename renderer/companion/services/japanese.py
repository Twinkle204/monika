"""Offline GPT-SoVITS bridge. The model adapter and reference clips live in voice-local."""
import base64
import io
import json
import queue
import re
import sys
import threading
from pathlib import Path
from types import SimpleNamespace

pipe = sys.stdout
sys.stdout = sys.stderr  # Keep library diagnostics out of the audio pipe.
sys.path.insert(0, str(Path(__file__).resolve().parents[3] / "voice-local"))
import audition as engine
import numpy as np
import soundfile as sf
import torch


jobs = queue.SimpleQueue()
latest = None


def receive():
    global latest
    try:
        for line in sys.stdin:
            job = json.loads(line)
            if "cancel" in job:
                if latest == job["cancel"]:
                    latest = None
            else:
                latest = job["id"]
                jobs.put(job)
            del job
    finally:
        latest = None
        jobs.put(None)


def check_cancelled(*_):
    if active != latest:
        raise InterruptedError


def parts(text):
    # The decoder has a 350-token limit. Prefer punctuation to splitting a word.
    while len(text) > 36:
        cuts = [i + 1 for i, c in enumerate(text[:36]) if c in "。！？!?、，,　 "]
        cut = cuts[-1] if cuts else 36
        yield text[:cut]
        text = text[cut:]
    if text:
        yield text


def speak(text, style):
    segments = []
    for part in parts(text):
        check_cancelled()
        if not re.search(r"[ぁ-ヺ一-龯a-zA-Z0-9０-９]", part):
            continue
        for refs, seed, temp in presets[style]:
            engine.a.temperature = temp
            try:
                wav = engine.generate(refs, part, seed, 1)
            except ValueError:
                continue
            duration = len(wav) / engine.rate
            if max(.38, len(part) * .07) <= duration <= min(12, 2 + len(part) * .39):
                if not segments:
                    # Keep 50 ms before the first faint sound. Leave sentence breaks intact.
                    start = int(np.argmax(np.abs(wav) > .0005))
                    wav = wav[max(0, start - engine.rate // 20):]
                segments.append(wav)
                break
        else:
            raise ValueError("No usable reading")
    if not segments:
        raise ValueError("Empty utterance")
    buf = io.BytesIO()
    sf.write(buf, np.concatenate(segments), engine.rate, format="WAV", subtype="PCM_16")
    return base64.b64encode(buf.getvalue()).decode("ascii")


with torch.inference_mode():
    engine.a = SimpleNamespace(tail=.30)
    engine.hubert, engine.gpt, engine.decoder, engine.data, engine.speaker = engine.load("v2ProPlus")
    engine.rate = engine.data["sampling_rate"]
    voices = [engine.reference(k) for k in ("normal-03", "normal-01", "normal-04")]

    def preset(cue, tail, seed, temp):
        engine.a.tail = tail
        prompt = engine.reference(cue)
        # Only the reading prompt changes. Keep Y's three timbre references.
        return [prompt[:2] + voices[0][2:], *voices[1:]], seed, temp

    daily = preset("smile-01", .22, 218, .88)
    gentle = preset("smile-01", .23, 58, .78)
    bright = preset("smile-07", .30, 111, .82)
    presets = {"daily": [daily, gentle, (voices, 111, .82)], "bright": [bright, daily, gentle]}
    # Called once per generated token. Do not wait for a long sentence to finish.
    engine.gpt.ar_predict_layer.register_forward_pre_hook(check_cancelled)
    threading.Thread(target=receive, daemon=True).start()
    print("ready", file=pipe, flush=True)
    while (job := jobs.get()) is not None:
        active = job["id"]
        try:
            if not 0 < len(job["text"]) <= 180:
                raise ValueError("Text length")
            result = "wav:" + speak(job["text"], job["voice"])
        except InterruptedError:
            continue
        except (KeyError, TypeError, ValueError, RuntimeError):
            result = "error"
        finally:
            del job
        if latest == active:
            print(f"{active}:{result}", file=pipe, flush=True)
        del result
