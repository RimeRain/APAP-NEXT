"""Export local calibration templates and independent reference observations. Run with -B."""
import argparse
import json
from pathlib import Path
import sys

import cv2
import numpy as np

parser = argparse.ArgumentParser()
parser.add_argument("star", type=Path)
parser.add_argument("--templates-only", action="store_true")
parser.add_argument("--fp32", action="store_true", help="Use FP32 in OpenVINO for a like-precision comparison")
parser.add_argument("--session", default="20261217_174910_2efab8")
parser.add_argument("--seq", type=int, nargs="+")
args = parser.parse_args()
star = args.star.resolve()
sys.path.insert(0, str(star))

from amount_reader import _normalized
from chest_perception import ChestPerceptionFacade, FramePacket
from yolo_detector import OpenVinoYoloDetector
from digit_bank_review import build_full_digit_bank
from layout_compat import load_templates

out = Path(__file__).resolve().parent / ".local" / "zh-CN"
out.mkdir(exist_ok=True, parents=True)


def save(name, img):
    cv2.imencode(".png", img)[1].tofile(out / (name + ".png"))


hud = load_templates()
bank, reserved = build_full_digit_bank()
save("prompt", hud["prompt"])
save("currency", hud["money"][0][:, :47])
for name in ("essence", "mount"):
    for i, img in enumerate(hud[name]):
        save(f"{name}{i}", img)
for t, digits in bank.items():
    for digit, img in digits.items():
        save(f"{t}-{digit}", _normalized(img).astype(np.uint8) * 255)
if args.templates_only:
    sys.exit()

samples = {
    "20261217_174910_2efab8": [19, 32, 33, 37, 38, 49, 60, 62, 69, 70, 71, 142, 143, 150,
                              158, 170, 171, 172, 173, 285, 308, 310, 399, 400, 426, 429,
                              523, 524, 526, 527, 531, 532, 533, 535, 539, 545, 555,
                              570, 581, 583, 588, 589, 591, 598, 749, 751, 786],
    "20261217_205233_ac8602": [46, 47, 57, 59, 66],
}
if args.seq:
    samples = {args.session: args.seq}
detector = OpenVinoYoloDetector()
detector.ensure_loaded()
if args.fp32:
    import openvino as ov
    detector._compiled = ov.Core().compile_model(str(detector.config.model_path), "CPU",
                                                {"INFERENCE_PRECISION_HINT": "f32"})
    detector._output_port = detector._compiled.output(0)
print(detector._compiled.get_property("INFERENCE_PRECISION_HINT"))
vision = ChestPerceptionFacade(hud_templates=hud, digit_templates=bank)
rows = []
for session, seqs in samples.items():
    folder = star / "captures" / session
    index = {r["seq"]: r for r in map(json.loads, (folder / "frames.jsonl").read_text("utf-8").splitlines())}
    for seq in seqs:
        if (session, seq) in reserved:
            raise ValueError("calibration sample")
        row = index[seq]
        path = folder / row["file"]
        bgr = cv2.imdecode(np.fromfile(path, np.uint8), cv2.IMREAD_COLOR)
        packet = FramePacket(row["seconds"], seq, native_frame=bgr)
        snap = vision.inspect(packet)
        boxes = detector(packet)
        result = dict(path=str(path), seq=seq, ms=round(1000 * row["seconds"]),
                      mount=snap.is_mounted, prompt=snap.f_prompt_visible,
                      hp=snap.enemy_hp_bar_visible, amount=snap.reward.yuni_amount,
                      essence=snap.reward.essence_count,
                      boxes=[[b.label, b.confidence, *b.xyxy] for b in boxes])
        rows.append(result)
        print(seq, result["mount"], result["amount"], result["essence"],
              [(b.label, round(b.confidence, 3)) for b in boxes], flush=True)
name = "reference-fp32.json" if args.fp32 else "reference.json"
(out.parent / name).write_text(json.dumps(rows), encoding="utf-8")
