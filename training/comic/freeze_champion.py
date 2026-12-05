"""Create the immutable champion_A2 snapshot without retraining anything."""
from __future__ import annotations

import hashlib
import importlib.util
import json
from pathlib import Path
import shutil
import sys
import torch


E = Path(__file__).resolve().parent
R = E.parents[1]
SOURCE = R / "experiments/palette_boundary_student_v2"
DEST = E / "champion_A2"
FAILED = R / "experiments/student_probe_s0_f2plus_v1"


def sha(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for block in iter(lambda: f.read(1024 * 1024), b""):
            h.update(block)
    return h.hexdigest()


def save_json(path: Path, value) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def copy(relative: str, target: str | None = None) -> Path:
    src = SOURCE / relative
    dst = DEST / (target or relative)
    dst.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(src, dst)
    return dst


def export_w8a16(source_checkpoint: Path, output: Path) -> None:
    checkpoint = torch.load(source_checkpoint, map_location="cpu", weights_only=False)
    master = checkpoint["model"]
    layers = {}
    for name, tensor in master.items():
        value = tensor.detach().cpu()
        if name.endswith(".weight") and value.ndim == 4:
            scale = value.abs().amax((1, 2, 3), keepdim=True).clamp_min(1e-8) / 127.0
            integer = torch.round(value / scale).clamp(-127, 127).to(torch.int8)
            layers[name[:-7]] = {
                "weight_int8": integer,
                "weight_scale_fp32_per_output_channel": scale[:, 0, 0, 0].to(torch.float32),
                "bias_fp32": master[name[:-7] + ".bias"].detach().cpu().to(torch.float32),
            }
    torch.save({
        "format": "PaletteBoundaryStudent_A2_W8_A16_simulation_v1",
        "source_checkpoint_sha256": sha(source_checkpoint),
        "variant": "A2",
        "palette_classes": 64,
        "master_state_dict": master,
        "quantized_convolution_layers": layers,
        "weight_contract": "signed symmetric per-output-channel W8; q in [-127,127]",
        "bias_contract": "FP32 bias, matching frozen champion implementation",
        "activation_contract": {
            "unsigned_A16": "round(clamp(x,0,bound)/(bound/65535))",
            "signed_A16": "round(clamp(x,-bound,bound)/(bound/32767))",
            "bounds": {"input": 1.0, "hidden": 8.0, "logits": 16.0},
        },
        "softmax_at_inference": False,
        "decode": "argmax then frozen 64-colour LUT",
    }, output)


def main() -> None:
    if DEST.exists():
        raise SystemExit("champion_A2 already exists; refusing to overwrite. Run verify_champion.py instead.")
    DEST.mkdir(parents=True)
    copied = [
        copy("palette_boundary.py", "code/palette_boundary.py"),
        copy("config.json"),
        copy("state.json", "source_state.json"),
        copy("data/palette.json"),
        copy("data/manifest.json"),
        copy("run/A2/last.pt", "checkpoints/fp32_checkpoint.pt"),
        copy("run/A2/summary.json", "checkpoints/training_summary.json"),
        copy("run/A2/training.jsonl", "checkpoints/training.jsonl"),
        copy("reports/evaluation.json"),
        copy("reports/final_student_review_8.png"),
    ]
    for sample in sorted((SOURCE / "data/samples").glob("*.npz")):
        copied.append(copy(f"data/samples/{sample.name}"))
    fp32 = DEST / "checkpoints/fp32_checkpoint.pt"
    w8a16 = DEST / "checkpoints/w8a16_checkpoint.pt"
    export_w8a16(fp32, w8a16)
    copied.append(w8a16)

    raw_registry = []
    source_manifest = json.loads((SOURCE / "data/manifest.json").read_text(encoding="utf-8"))
    loop_manifest = json.loads((R / "experiments/student_fpga_first_loop_v1/data/manifest.json").read_text(encoding="utf-8"))
    sources = {row["id"]: row for row in loop_manifest["records"]}
    for row in source_manifest["records"]:
        raw = sources[row["id"]]
        path = R / raw["source"]
        raw_registry.append({
            "id": row["id"], "source": raw["source"], "source_exists": path.is_file(),
            "recorded_sha256": raw["source_sha256"],
            "verified_sha256": sha(path) if path.is_file() else None,
            "source_kind": "raw_RGBX" if path.suffix.lower() == ".bin" else "legacy_preview_only",
        })
    save_json(DEST / "data/raw_source_registry.json", raw_registry)
    copied.append(DEST / "data/raw_source_registry.json")
    save_json(DEST / "preprocess_contract.json", {
        "input": "640x480 RGBX uint8",
        "student_input": "160x120 RGB uint8",
        "formula": "rounded mean of RGB source pixels at (4y+1,4x+1), (4y+1,4x+2), (4y+2,4x+1), (4y+2,4x+2)",
        "alpha_or_X_channel_used": False,
        "implementation": "../preprocess.py",
    })
    copied.append(DEST / "preprocess_contract.json")
    manifest = {
        "identity": "champion_A2",
        "status": "USER_DESIGNATED_VISUAL_CHAMPION_BASELINE",
        "training_performed_during_freeze": False,
        "source_experiment": str(SOURCE.relative_to(R)).replace("\\", "/"),
        "source_checkpoint_sha256": sha(SOURCE / "run/A2/last.pt"),
        "fp32_checkpoint": "checkpoints/fp32_checkpoint.pt",
        "w8a16_checkpoint": "checkpoints/w8a16_checkpoint.pt",
        "note": "Both modes use the same QAT-trained master parameters; FP32 disables fake quantization, W8/A16 follows the frozen simulation contract.",
        "files": {str(p.relative_to(DEST)).replace("\\", "/"): sha(p) for p in sorted(copied)},
    }
    save_json(DEST / "manifest.json", manifest)

    state_path = E / "state.json"
    state = json.loads(state_path.read_text(encoding="utf-8"))
    state["champion_A2_frozen"] = True
    state["champion_manifest_sha256"] = sha(DEST / "manifest.json")
    state["failed_7_image_candidate_marked"] = True
    save_json(state_path, state)

    failed_state_path = FAILED / "state.json"
    failed_state = json.loads(failed_state_path.read_text(encoding="utf-8"))
    failed_state.update({
        "status": "FAILED_CANDIDATE_7_TRAIN_IMAGES_DO_NOT_CONTINUE",
        "outcome": "Failed candidate for champion-preserving F2+ adaptation; do not add steps or QAT",
        "superseded_by": "../A2_F2plus_adapt_v1",
        "additional_training_allowed": False,
        "additional_QAT_allowed": False,
    })
    save_json(failed_state_path, failed_state)
    print("CHAMPION_FROZEN", sha(DEST / "manifest.json"))


if __name__ == "__main__":
    main()
