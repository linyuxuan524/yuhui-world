"""ONNX inference with a geometrically consistent full-frame comparison."""
import argparse
import json
from pathlib import Path

import numpy as np
import onnxruntime as ort
from PIL import Image, ImageDraw, ImageOps


def convert(model, source, destination, block=None):
    source, destination = Path(source), Path(destination)
    destination.mkdir(parents=True, exist_ok=True)
    with Image.open(source) as image:
        original = ImageOps.exif_transpose(image).convert("RGB")
    model_input = original.resize((160, 160), Image.Resampling.BILINEAR)
    x = np.asarray(model_input, dtype=np.float32).transpose(2, 0, 1)[None].copy() / 255
    session = ort.InferenceSession(str(model), providers=["CPUExecutionProvider"])
    output = session.run(None, {session.get_inputs()[0].name: x})[0]
    if output.shape != (1, 3, 160, 160) or not np.isfinite(output).all():
        raise ValueError(f"Invalid model output: {output.shape}")
    report = dict(original_size=list(original.size), input_shape=list(x.shape),
                  output_shape=list(output.shape), resize="Full-frame stretch to 160x160, as trained",
                  pixel_range=[float(output.min()), float(output.max())])
    if block is not None:
        if block not in (2, 4):
            raise ValueError("Block must be 2 or 4")
        b = output.reshape(1, 3, 160 // block, block, 160 // block, block)
        report["block_error"] = float(np.max(np.abs(b - b[:, :, :, :1, :, :1])))
    styled = Image.fromarray(np.rint(np.clip(output[0].transpose(1, 2, 0), 0, 1) * 255).astype("uint8"))
    stem = source.stem
    native = destination / f"{stem}_v5_160.png"
    preview = destination / f"{stem}_v5_preview.png"
    comparison = destination / f"{stem}_v5_comparison.png"
    styled.save(native)
    styled.resize((640, 640), Image.Resampling.NEAREST).save(preview)
    # Both panels use the entire frame stretched to the same square; no hidden center crop.
    canvas = Image.new("RGB", (1288, 676), "white")
    canvas.paste(original.resize((640, 640), Image.Resampling.LANCZOS), (0, 36))
    canvas.paste(styled.resize((640, 640), Image.Resampling.NEAREST), (648, 36))
    draw = ImageDraw.Draw(canvas)
    draw.text((8, 10), "Full input frame (square resize)", fill="black")
    draw.text((656, 10), "Model output (nearest preview)", fill="black")
    canvas.save(comparison)
    report.update(native=str(native), preview=str(preview), comparison=str(comparison))
    (destination / f"{stem}_inference.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("image", type=Path)
    parser.add_argument("--model", type=Path, required=True)
    parser.add_argument("--output", type=Path, default=Path("inference_outputs"))
    parser.add_argument("--block", type=int, choices=[2, 4])
    args = parser.parse_args()
    print(json.dumps(convert(args.model, args.image, args.output, args.block), indent=2))
