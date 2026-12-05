"""Train two V5 variants and evaluate the frozen V4 baseline on a fixed split."""
import argparse
import csv
from datetime import datetime
import json
from pathlib import Path
import random
import shutil
import time

import numpy as np
import torch
from torch.nn import functional as F
from torch.utils.data import DataLoader
from PIL import Image, ImageDraw

from data import PairDataset, input_tensor, read_manifest
from io_utils import sha256, zip_directory
from models import DetailGridNet, V4Net
from objectives import Objectives, saturation


def seed_all(seed):
    random.seed(seed)
    np.random.seed(seed)
    torch.manual_seed(seed)
    if torch.cuda.is_available():
        torch.cuda.manual_seed_all(seed)


def save_json(path, value):
    Path(path).write_text(json.dumps(value, ensure_ascii=False, indent=2), encoding="utf-8")


def write_csv(path, rows):
    if rows:
        with Path(path).open("w", newline="", encoding="utf-8-sig") as handle:
            writer = csv.DictWriter(handle, fieldnames=list(rows[0]))
            writer.writeheader()
            writer.writerows(rows)


def image_from_tensor(x):
    array = x.detach().cpu().squeeze(0).permute(1, 2, 0).numpy()
    return Image.fromarray(np.rint(array.clip(0, 1) * 255).astype("uint8"))


def save_panel(path, panels, scale=2):
    width, label_height = 160 * scale, 28
    canvas = Image.new("RGB", (width * len(panels), width + label_height), "white")
    draw = ImageDraw.Draw(canvas)
    for i, (title, image) in enumerate(panels):
        if isinstance(image, torch.Tensor):
            image = image_from_tensor(image)
        canvas.paste(image.resize((width, width), Image.Resampling.NEAREST), (i * width, label_height))
        draw.text((i * width + 5, 7), title, fill="black")
    canvas.save(path)


def block_error(x, block):
    b, c, h, w = x.shape
    blocks = x.reshape(b, c, h // block, block, w // block, block)
    return float((blocks - blocks[:, :, :, :1, :, :1]).abs().max())


def load_v4(root, device):
    model = V4Net().to(device)
    saved = torch.load(root / "weights/v4_stage2.pt", map_location=device, weights_only=True)
    model.load_state_dict(saved["model_state_dict"], strict=True)
    return model.eval().requires_grad_(False)


@torch.no_grad()
def evaluate(model, dataset, objective, device, block):
    model.eval()
    rows = []
    for index, row in enumerate(dataset.rows):
        x, target = dataset[index]
        x, target = x.unsqueeze(0).to(device), target.unsqueeze(0).to(device)
        output = model(x)
        if not torch.isfinite(output).all():
            raise FloatingPointError("Non-finite evaluation output")
        total, terms = objective(output, target)
        rows.append(dict(
            id=row["id"], split=row["split"], total=float(total),
            **{k: float(v) for k, v in terms.items()},
            saturation_output=float(saturation(output).mean()),
            saturation_target=float(saturation(target).mean()),
            clipped_fraction=float(((output <= 0) | (output >= 1)).float().mean()),
            block_error=block_error(output, block),
        ))
    summary = {k: float(np.mean([r[k] for r in rows])) for k in rows[0] if k not in ("id", "split")}
    return summary, rows


def export_onnx(model, example, output_path):
    import onnx
    import onnxruntime as ort
    model = model.cpu().eval()
    example = example.cpu()
    torch.onnx.export(model, example, str(output_path), input_names=["input"], output_names=["output"], opset_version=17, dynamo=False)
    graph = onnx.load(str(output_path))
    onnx.checker.check_model(graph)
    session = ort.InferenceSession(str(output_path), providers=["CPUExecutionProvider"])
    runtime = session.run(None, {session.get_inputs()[0].name: example.numpy()})[0]
    with torch.no_grad():
        expected = model(example).numpy()
    np.testing.assert_allclose(runtime, expected, atol=2e-5, rtol=2e-4)
    if runtime.shape != (1, 3, 160, 160) or not np.isfinite(runtime).all():
        raise RuntimeError("Invalid ONNX output")
    error = block_error(torch.from_numpy(runtime), model.block_size)
    if error > 1e-6:
        raise RuntimeError(f"Broken hard-grid constraint: {error}")
    return dict(shape=list(runtime.shape), max_pytorch_difference=float(np.max(np.abs(runtime - expected))),
                block_error=error, finite=True, operators=sorted({n.op_type for n in graph.graph.node}),
                hardware_compatibility="Not validated on Efinix/Ti60")


def checkpoint(model, step, metrics, config, manifest_hash):
    return dict(format="detail_grid_v5", model_state_dict=model.state_dict(), grid_size=model.grid_size,
                block_size=model.block_size, image_size=160, step=step, validation_metrics=metrics,
                config=config, manifest_sha256=manifest_hash)


def train_variant(root, out, grid, args, objective, manifest, v4):
    seed_all(args.seed)
    device = next(objective.parameters()).device
    model = DetailGridNet(grid).to(device)
    train_set = PairDataset(root, [r for r in manifest["pairs"] if r["split"] == "train"], augment=True)
    validation = PairDataset(root, [r for r in manifest["pairs"] if r["split"] == "validation"])
    loader = DataLoader(train_set, batch_size=args.batch_size, shuffle=True, num_workers=0)
    optimizer = torch.optim.AdamW(model.parameters(), lr=args.lr, weight_decay=1e-4)
    scheduler = torch.optim.lr_scheduler.CosineAnnealingLR(optimizer, args.steps, eta_min=args.lr * .1)
    scaler = torch.amp.GradScaler("cuda", enabled=device.type == "cuda")
    variant = out / f"grid{grid}"
    variant.mkdir()
    best_metrics, _ = evaluate(model, validation, objective, device, model.block_size)
    history = [dict(step=0, **best_metrics)]
    best_score, best_step, stale = best_metrics["total"], 0, 0
    config = {k: str(v) if isinstance(v, Path) else v for k, v in vars(args).items()}
    manifest_hash = sha256(root / "dataset_manifest.json")
    best_path = variant / "best.pt"
    torch.save(checkpoint(model, 0, best_metrics, config, manifest_hash), best_path)
    iterator, logs = iter(loader), []
    started = time.perf_counter()
    for step in range(1, args.steps + 1):
        try:
            x, target = next(iterator)
        except StopIteration:
            iterator = iter(loader)
            x, target = next(iterator)
        x, target = x.to(device), target.to(device)
        model.train()
        optimizer.zero_grad(set_to_none=True)
        with torch.autocast(device_type=device.type, enabled=device.type == "cuda", dtype=torch.float16):
            output = model(x)
        # Color, gradients and perceptual objectives stay in float32.
        loss, terms = objective(output.float(), target.float())
        if not torch.isfinite(loss):
            raise FloatingPointError(f"Non-finite grid{grid} loss at step {step}")
        scaler.scale(loss).backward()
        scaler.unscale_(optimizer)
        norm = torch.nn.utils.clip_grad_norm_(model.parameters(), 2., error_if_nonfinite=True)
        scaler.step(optimizer)
        scaler.update()
        scheduler.step()
        if step == 1 or step % 50 == 0 or step == args.steps:
            logs.append(dict(step=step, total=float(loss.detach()), gradient_norm=float(norm),
                             lr=scheduler.get_last_lr()[0], **{k: float(v.detach()) for k, v in terms.items()}))
            print(f"grid{grid} step {step}/{args.steps}: train loss {float(loss.detach()):.5f}", flush=True)
        if step % args.eval_every == 0 or step == args.steps:
            metrics, rows = evaluate(model, validation, objective, device, model.block_size)
            history.append(dict(step=step, **metrics))
            if metrics["total"] < best_score - 1e-5:
                best_score, best_step, best_metrics, stale = metrics["total"], step, metrics, 0
                torch.save(checkpoint(model, step, metrics, config, manifest_hash), best_path)
            else:
                stale += 1
            torch.save(checkpoint(model, step, metrics, config, manifest_hash), variant / "last.pt")
            write_csv(variant / "validation_history.csv", history)
            write_csv(variant / "training_history.csv", logs)
            print(f"grid{grid} validation {metrics['total']:.5f}; best step {best_step}", flush=True)
            x0, t0 = validation[0]
            with torch.no_grad():
                input0 = x0.unsqueeze(0).to(device)
                save_panel(variant / "progress.png", [("Input 160x160", x0), ("Reference", t0),
                           ("V4 (seen in training)", v4(input0)), (f"V5 grid{grid} step{step}", model(input0))])
            if stale >= args.patience and step >= min(1000, args.steps):
                print(f"Early stop grid{grid}: no validation improvement in {stale} evaluations", flush=True)
                break
    saved = torch.load(best_path, map_location=device, weights_only=True)
    model.load_state_dict(saved["model_state_dict"])
    model.eval()
    best_metrics, rows = evaluate(model, validation, objective, device, model.block_size)
    write_csv(variant / "validation_best.csv", rows)
    write_csv(variant / "training_history.csv", logs)
    write_csv(variant / "validation_history.csv", history)
    export = export_onnx(model, validation[0][0].unsqueeze(0), variant / "model.onnx")
    save_json(variant / "onnx_validation.json", export)
    report = dict(grid_size=grid, block_size=model.block_size, parameters=sum(p.numel() for p in model.parameters()),
                  best_step=best_step, completed_steps=step, improved_from_initial=best_step > 0,
                  best_validation=best_metrics, initial_validation=history[0], elapsed_seconds=time.perf_counter() - started,
                  onnx=export)
    save_json(variant / "report.json", report)
    return model.cpu().eval(), report


@torch.no_grad()
def comparisons(root, out, manifest, models):
    destination = out / "comparisons"
    destination.mkdir()
    validation = PairDataset(root, [r for r in manifest["pairs"] if r["split"] == "validation"])
    for i, row in enumerate(validation.rows):
        x, target = validation[i]
        panels = [("Input (same full frame)", x), ("Reference", target)]
        for name, model in models.items():
            y = model(x.unsqueeze(0))
            panels.append((name, y))
            image_from_tensor(y).save(destination / f"validation_{row['id']}_{name.split()[0]}.png")
        save_panel(destination / f"validation_{row['id']}_comparison.png", panels)
    for row in manifest.get("preview_only", []):
        x = input_tensor(root / row["path"])
        panels = [("Input (same full frame)", x)]
        for name, model in models.items():
            y = model(x)
            panels.append((name, y))
            image_from_tensor(y).save(destination / f"preview_{Path(row['path']).stem}_{name.split()[0]}.png")
        save_panel(destination / f"preview_{Path(row['path']).stem}_comparison.png", panels)


def curves(out, reports):
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt
    fig, axes = plt.subplots(1, 3, figsize=(13, 3.5))
    for report in reports:
        grid = report["grid_size"]
        with (out / f"grid{grid}" / "validation_history.csv").open(encoding="utf-8-sig") as handle:
            rows = list(csv.DictReader(handle))
        for axis, metric in zip(axes, ("total", "edge", "palette")):
            axis.plot([int(r["step"]) for r in rows], [float(r[metric]) for r in rows], label=f"grid{grid}")
            axis.set_title(f"Validation {metric} (lower better)")
            axis.set_xlabel("Steps")
            axis.grid(alpha=.3)
            axis.legend()
    fig.tight_layout()
    fig.savefig(out / "validation_curves.png", dpi=150)
    plt.close(fig)


def main():
    # Fail before training if export/plot dependencies are missing.
    import matplotlib
    import onnx
    import onnxruntime
    parser = argparse.ArgumentParser()
    parser.add_argument("--data", type=Path, default=Path(__file__).parent)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--grids", type=int, nargs="+", default=[40, 80], choices=[40, 80])
    parser.add_argument("--steps", type=int, default=4000)
    parser.add_argument("--eval-every", type=int, default=250)
    parser.add_argument("--patience", type=int, default=6)
    parser.add_argument("--batch-size", type=int, default=4)
    parser.add_argument("--lr", type=float, default=1e-4)
    parser.add_argument("--seed", type=int, default=83)
    parser.add_argument("--device", choices=["auto", "cpu", "cuda"], default="auto")
    args = parser.parse_args()
    if min(args.steps, args.eval_every, args.batch_size, args.patience) < 1 or len(set(args.grids)) != len(args.grids):
        parser.error("Steps/intervals/batch/patience must be positive; grids must be unique")
    root, out = args.data.resolve(), args.output.resolve()
    if out.exists():
        raise FileExistsError(f"Use a new output directory to preserve old results: {out}")
    out.mkdir(parents=True)
    torch.set_num_threads(4)
    device = torch.device(("cuda" if torch.cuda.is_available() else "cpu") if args.device == "auto" else args.device)
    seed_all(args.seed)
    manifest = read_manifest(root)
    objective = Objectives(root / "weights/mobilenet_v3_small-047dcff4.pth").to(device).eval()
    v4 = load_v4(root, device)
    validation = PairDataset(root, [r for r in manifest["pairs"] if r["split"] == "validation"])
    baseline, rows = evaluate(v4, validation, objective, device, 4)
    write_csv(out / "v4_reference_metrics.csv", rows)
    print(f"Device: {device}; pairs: {len(manifest['pairs'])}; train={len(manifest['pairs']) - len(validation)} validation={len(validation)}", flush=True)
    print("V4 saw all 11 pairs previously. Its numbers are NOT held-out validation.", flush=True)
    models, reports = {}, []
    for grid in args.grids:
        model, report = train_variant(root, out, grid, args, objective, manifest, v4)
        models[f"V5-grid{grid}"] = model
        reports.append(report)
    winner = min(reports, key=lambda r: r["best_validation"]["total"])
    selected = out / f"grid{winner['grid_size']}"
    shutil.copy2(selected / "best.pt", out / "selected.pt")
    shutil.copy2(selected / "model.onnx", out / "selected.onnx")
    comparisons(root, out, manifest, {"V4-reference (seen)": v4.cpu(), **models})
    curves(out, reports)
    summary = dict(format="mosaic_v5_comparison", created=datetime.now().isoformat(), device=str(device),
                   steps_requested=args.steps, smoke_only=args.steps < 100, train_ids=[r["id"] for r in manifest["pairs"] if r["split"] == "train"],
                   validation_ids=[r["id"] for r in manifest["pairs"] if r["split"] == "validation"],
                   baseline_v4=baseline, baseline_caveat="V4 trained on all 11 pairs; not an unseen-validation baseline",
                   target_comparison="Same 160x160 reference and objective for both grid sizes",
                   loss_weights=objective.weights, variants=reports, selected_grid=winner["grid_size"],
                   selected_by="Lowest fixed objective on 3 V5-held-out images; inspect previews before deployment",
                   limitations=["Small validation set", "Repeated validation is model selection, not an independent test", "Hardware compatibility not tested"],
                   input_manifest_sha256=sha256(root / "dataset_manifest.json"))
    save_json(out / "run_config.json", summary)
    shutil.copy2(root / "dataset_manifest.json", out / "dataset_manifest.json")
    for name in ("models.py", "data.py", "objectives.py", "train.py", "infer.py", "io_utils.py"):
        shutil.copy2(root / name, out / name)
    archive = zip_directory(out, out.with_suffix(".zip"))
    print(f"Selected grid: {winner['grid_size']}; result ZIP: {archive}", flush=True)


if __name__ == "__main__":
    main()
