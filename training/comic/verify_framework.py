"""Verify the controlled-adaptation gates without starting training or hardware work."""
from __future__ import annotations

import json
from pathlib import Path
import sys

import torch

E = Path(__file__).resolve().parent
sys.path.insert(0, str(E))
from model import load_state  # noqa: E402


def read(path):
    return json.loads(Path(path).read_text(encoding="utf-8"))


def main() -> None:
    cfg = read(E / "config.json")
    state = read(E / "state.json")
    champion_check = read(E / "reports/champion_verification.json")
    capture_check = read(E / "reports/capture_audit.json")
    failed = read(E.parent / "student_probe_s0_f2plus_v1/state.json")
    model, _ = load_state(E / "champion_A2/checkpoints/fp32_checkpoint.pt")
    parameters = sum(value.numel() for value in model.parameters())
    errors = []
    if not champion_check["valid"] or not state["champion_A2_frozen"]:
        errors.append("champion is not valid/frozen")
    if failed["status"] != "FAILED_CANDIDATE_7_TRAIN_IMAGES_DO_NOT_CONTINUE":
        errors.append("7-image candidate is not marked failed")
    if failed.get("additional_training_allowed") or failed.get("additional_QAT_allowed"):
        errors.append("failed candidate still allows training/QAT")
    if parameters != 16777:
        errors.append(f"architecture parameter drift: {parameters}")
    if cfg["fixed_contract"]["palette_classes"] != 64:
        errors.append("palette class count drift")
    if state["full_network_update_started"] or state["QAT_started"]:
        errors.append("forbidden training stage was started")
    if state["C++_started"] or state["RTL_started"] or state["board_replacement_started"]:
        errors.append("downstream hardware stage was started")
    if capture_check["ready"] != state["capture_dataset_gate_passed"]:
        errors.append("capture gate state mismatch")
    train_source = (E / "train_fp32_adaptation.py").read_text(encoding="utf-8")
    if "--qat" in train_source.lower():
        errors.append("FP32 trainer unexpectedly exposes a QAT path")
    result = {
        "valid": not errors,
        "status": state["status"],
        "champion_manifest_sha256": state["champion_manifest_sha256"],
        "champion_parameters": parameters,
        "palette_classes": cfg["fixed_contract"]["palette_classes"],
        "captured_frames": state["captured_real_RGBX_frames"],
        "capture_gate_passed": state["capture_dataset_gate_passed"],
        "adaptation_started": state["stage1_head_only_started"],
        "QAT_started": state["QAT_started"],
        "C++_RTL_board_started": any((state["C++_started"], state["RTL_started"], state["board_replacement_started"])),
        "errors": errors,
    }
    (E / "reports/framework_verification.json").write_text(
        json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8"
    )
    print(json.dumps(result, ensure_ascii=False, indent=2))
    if errors:
        raise SystemExit(1)


if __name__ == "__main__":
    main()
