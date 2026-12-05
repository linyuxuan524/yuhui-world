"""Fail closed if any frozen champion file or source-data hash drifts."""
from __future__ import annotations

import hashlib
import importlib.util
import json
from pathlib import Path
import sys
import torch

sys.dont_write_bytecode = True


E = Path(__file__).resolve().parent
C = E / "champion_A2"


def sha(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main() -> None:
    manifest = json.loads((C / "manifest.json").read_text(encoding="utf-8"))
    errors = []
    for relative, expected in manifest["files"].items():
        path = C / relative
        if not path.is_file():
            errors.append(f"missing: {relative}")
        elif sha(path) != expected:
            errors.append(f"hash drift: {relative}")
    fp32 = torch.load(C / manifest["fp32_checkpoint"], map_location="cpu", weights_only=False)
    w8a16 = torch.load(C / manifest["w8a16_checkpoint"], map_location="cpu", weights_only=False)
    if set(fp32["model"]) != set(w8a16["master_state_dict"]):
        errors.append("FP32/W8A16 state keys differ")
    for key in fp32["model"]:
        if not torch.equal(fp32["model"][key], w8a16["master_state_dict"][key]):
            errors.append(f"FP32/W8A16 master parameter drift: {key}")
            break
    for layer_name, packed in w8a16["quantized_convolution_layers"].items():
        weight = fp32["model"][layer_name + ".weight"]
        scale = weight.abs().amax((1, 2, 3), keepdim=True).clamp_min(1e-8) / 127.0
        expected = torch.round(weight / scale).clamp(-127, 127).to(torch.int8)
        if not torch.equal(expected, packed["weight_int8"]):
            errors.append(f"W8 packed weight drift: {layer_name}")
            break

    # Prove the small self-contained adaptation model remains bit-exact to the
    # frozen original implementation in both FP32 and W8/A16 simulation modes.
    sys.path.insert(0, str(E.parent / "student_fpga_first_loop_v1"))
    sys.path.insert(0, str(E.parent / "cel_shading_deploy_aware/deps"))
    spec = importlib.util.spec_from_file_location("frozen_champion_code", C / "code/palette_boundary.py")
    frozen_code = importlib.util.module_from_spec(spec)
    assert spec.loader is not None
    spec.loader.exec_module(frozen_code)
    sys.path.insert(0, str(E))
    from model import PaletteBoundaryStudent as AdaptationModel
    frozen_model = frozen_code.PaletteBoundaryStudent("A2")
    adaptation_model = AdaptationModel()
    frozen_model.load_state_dict(fp32["model"])
    adaptation_model.load_state_dict(fp32["model"])
    torch.manual_seed(2026100702)
    probe = torch.rand(1, 3, 120, 160)
    model_equivalence = {}
    for quantized in (False, True):
        with torch.no_grad():
            frozen_out = frozen_model(probe, quantized)
            adaptation_out = adaptation_model(probe, quantized)
        diffs = [float((left - right).abs().max()) for left, right in zip(frozen_out, adaptation_out)]
        model_equivalence["W8_A16" if quantized else "FP32"] = diffs
        if any(value != 0.0 for value in diffs):
            errors.append(f"adaptation model differs from frozen implementation: quantized={quantized}, max={diffs}")
    result = {
        "valid": not errors,
        "identity": manifest["identity"],
        "manifest_sha256": sha(C / "manifest.json"),
        "checked_files": len(manifest["files"]),
        "model_equivalence_max_abs_difference": model_equivalence,
        "errors": errors,
    }
    (E / "reports").mkdir(exist_ok=True)
    (E / "reports/champion_verification.json").write_text(
        json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8"
    )
    print(json.dumps(result, ensure_ascii=False, indent=2))
    if errors:
        raise SystemExit(1)


if __name__ == "__main__":
    main()
