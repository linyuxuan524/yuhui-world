"""FP32-only controlled adaptation initialized from immutable champion_A2.

Stage 1 trains only palette/boundary output heads with one new sample plus one
old-data replay sample per step. Stage 2 is fail-closed and can only unfreeze
full3 after a recorded stage1 review proves non-face retention succeeded while
face learning failed. This script contains no QAT path.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
import random
import sys

import numpy as np
import torch
import torch.nn.functional as F

E = Path(__file__).resolve().parent
sys.path.insert(0, str(E))
from model import load_state  # noqa: E402


def read_json(path: Path):
    return json.loads(path.read_text(encoding="utf-8"))


def save_json(path: Path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def sha(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def tensor_input(array, device):
    return torch.from_numpy(array.transpose(2, 0, 1).copy()).unsqueeze(0).to(device).float() / 255.0


def masked_mean(value, mask):
    return (value * mask).sum() / mask.sum().clamp_min(1.0)


def trainable(model, prefixes):
    selected = []
    for name, parameter in model.named_parameters():
        parameter.requires_grad = any(name.startswith(prefix) for prefix in prefixes)
        if parameter.requires_grad:
            selected.append(name)
    return selected


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--phase", choices=("heads", "last_block"), default="heads")
    parser.add_argument("--steps", type=int)
    args = parser.parse_args()
    cfg = read_json(E / "config.json")
    manifest_path = E / "data/adaptation_manifest.json"
    if not manifest_path.is_file():
        raise SystemExit("adaptation data is not prepared")
    manifest = read_json(manifest_path)
    if args.phase == "last_block":
        review_path = E / "reports/stage1_review.json"
        if not review_path.is_file():
            raise SystemExit("last_block forbidden: missing stage1_review.json")
        review = read_json(review_path)
        required = (review.get("nonface_class_consistency", 0) >= cfg["gates"]["fp32_nonface_class_consistency_min"]
                    and review.get("face_still_not_learned") is True
                    and review.get("severe_structure_regressions", 1) == 0
                    and review.get("authorize_last_block") is True)
        if not required:
            raise SystemExit("last_block condition not satisfied")
    device = "cuda" if torch.cuda.is_available() else "cpu"
    if device != "cuda":
        raise SystemExit("installed CUDA PyTorch is required; refusing silent CPU substitution")
    torch.manual_seed(cfg["seed"])
    np.random.seed(cfg["seed"])
    random.seed(cfg["seed"])
    champion_path = E / "champion_A2/checkpoints/fp32_checkpoint.pt"
    champion, champion_checkpoint = load_state(champion_path, device)
    champion.eval()
    for parameter in champion.parameters():
        parameter.requires_grad = False
    if args.phase == "heads":
        candidate, candidate_source = load_state(champion_path, device)
        initialization_sha = sha(champion_path)
        prefixes = cfg["training"]["stage1_trainable_prefixes"]
    else:
        previous = E / "runs/heads/fp32_last.pt"
        candidate, candidate_source = load_state(previous, device)
        initialization_sha = sha(previous)
        prefixes = cfg["training"]["stage2_optional_trainable_prefixes"]
    selected = trainable(candidate, prefixes)
    if not selected or any(not any(name.startswith(p) for p in prefixes) for name in selected):
        raise RuntimeError("trainable parameter scope violation")
    if any(parameter.requires_grad for name, parameter in candidate.named_parameters()
           if not any(name.startswith(prefix) for prefix in prefixes)):
        raise RuntimeError("frozen backbone violation")
    optimizer = torch.optim.AdamW([p for p in candidate.parameters() if p.requires_grad],
                                  lr=cfg["training"]["learning_rate"],
                                  weight_decay=cfg["training"]["weight_decay"])
    new_rows = [r for r in manifest["records"] if r["split"] == "train"]
    replay_paths = sorted((E / "champion_A2/data/samples").glob("*.npz"))
    if not new_rows or not replay_paths:
        raise RuntimeError("new-data or replay-data set is empty")
    steps = args.steps or cfg["training"]["stage1_steps"]
    rng = random.Random(cfg["seed"] + (1 if args.phase == "last_block" else 0))
    candidate.train()
    losses = []
    for step in range(1, steps + 1):
        new_row = rng.choice(new_rows)
        new = np.load(E / new_row["sample"])
        replay = np.load(rng.choice(replay_paths))
        x_new = tensor_input(new["student_input"], device)
        x_old = tensor_input(replay["student_input"], device)
        with torch.no_grad():
            old_new_logits, old_new_boundary = champion(x_new, False)
            old_replay_logits, old_replay_boundary = champion(x_old, False)
        logits, boundary_logits = candidate(x_new, False)
        replay_logits, replay_boundary = candidate(x_old, False)
        mask = torch.from_numpy(new["adapt_mask"].astype(np.float32)).to(device).unsqueeze(0)
        outside = 1.0 - mask
        target = torch.from_numpy(new["face_palette_target"].astype(np.int64)).to(device).unsqueeze(0)
        target_boundary = torch.from_numpy(new["face_boundary_target"].astype(np.float32)).to(device).unsqueeze(0)
        ce = F.cross_entropy(logits, target, reduction="none")
        old_class = old_new_logits.argmax(1)
        old_ce = F.cross_entropy(logits, old_class, reduction="none")
        logit_distill = F.smooth_l1_loss(logits, old_new_logits, reduction="none").mean(1)
        boundary_distill = F.smooth_l1_loss(boundary_logits[:, 0], old_new_boundary[:, 0], reduction="none")
        face_boundary = F.binary_cross_entropy_with_logits(boundary_logits[:, 0], target_boundary, reduction="none")
        replay_logit_loss = F.smooth_l1_loss(replay_logits, old_replay_logits)
        replay_boundary_loss = F.smooth_l1_loss(replay_boundary, old_replay_boundary)
        w = cfg["training"]
        loss = (
            w["inside_face_palette_ce"] * masked_mean(ce, mask)
            + w["inside_face_boundary_bce"] * masked_mean(face_boundary, mask)
            + w["outside_face_logit_distill"] * masked_mean(logit_distill, outside)
            + w["outside_face_hard_class"] * masked_mean(old_ce, outside)
            + w["outside_face_boundary_distill"] * masked_mean(boundary_distill, outside)
            + w["replay_logit_distill"] * replay_logit_loss
            + w["replay_boundary_distill"] * replay_boundary_loss
        )
        optimizer.zero_grad(set_to_none=True)
        loss.backward()
        torch.nn.utils.clip_grad_norm_([p for p in candidate.parameters() if p.requires_grad], w["gradient_clip_norm"])
        optimizer.step()
        losses.append(float(loss.detach()))
        if step % 100 == 0:
            print(f"STEP {step}/{steps} loss={losses[-1]:.6f}", flush=True)
    run = E / "runs" / args.phase
    run.mkdir(parents=True, exist_ok=True)
    checkpoint_path = run / "fp32_last.pt"
    torch.save({"model": candidate.state_dict(), "variant": "A2", "phase": args.phase,
                "initialized_from_sha256": initialization_sha, "champion_sha256": sha(champion_path),
                "adaptation_manifest_sha256": sha(manifest_path), "steps": steps,
                "QAT_used": False, "trainable_parameter_names": selected}, checkpoint_path)
    save_json(run / "summary.json", {"phase": args.phase, "steps": steps, "QAT_used": False,
                                      "checkpoint_sha256": sha(checkpoint_path),
                                      "initialized_from_sha256": initialization_sha,
                                      "trainable_parameter_names": selected,
                                      "final_loss": losses[-1], "minimum_loss": min(losses)})
    state_path = E / "state.json"
    state = read_json(state_path)
    state["stage1_head_only_started" if args.phase == "heads" else "stage2_last_block_started"] = True
    state["status"] = "FP32_CANDIDATE_REQUIRES_BLIND_VISUAL_GATE"
    save_json(state_path, state)
    print("FP32_ADAPTATION_COMPLETE_REQUIRES_BLIND_GATE", checkpoint_path)


if __name__ == "__main__":
    main()
