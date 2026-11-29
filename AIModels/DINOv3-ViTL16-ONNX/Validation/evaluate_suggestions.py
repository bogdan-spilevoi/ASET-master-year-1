"""Measure DINOv3 retrieval of known physical objects on controlled backgrounds."""
import argparse
import io
import json
import random
import subprocess
import zipfile
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw

GALLERY = (6, 8, 15, 23, 69, 76, 91, 10, 16, 43, 45, 59, 81, 89, 7, 49, 62, 93, 99, 29)
QUERIES = ((6, 45), (8, 90), (15, 135), (10, 180), (16, 45), (81, 90), (49, 135), (62, 180))
SIDE = 384


def compose(archive, object_id, angle, query, output):
    name = f"coil-100/obj{object_id}__{angle}.png"
    with Image.open(io.BytesIO(archive.read(name))) as source:
        rgb = source.convert("RGB")
    mask = Image.fromarray((np.max(np.asarray(rgb), axis=2) > 35).astype(np.uint8) * 255)
    bounds = mask.getbbox()
    if bounds is None:
        raise ValueError(f"No object foreground in {name}")
    foreground = rgb.crop(bounds)
    foreground.putalpha(mask.crop(bounds))
    foreground.thumbnail((102, 102) if query else (126, 126), Image.Resampling.LANCZOS)

    # Synthetic texture changes independently of the photographed object's identity.
    palette = ((126, 91, 53), (44, 107, 147), (118, 136, 82), (133, 62, 103))
    red, green, blue = palette[(object_id + (2 if query else 0)) % len(palette)]
    scene = Image.new("RGB", (SIDE, SIDE), (red, green, blue))
    draw = ImageDraw.Draw(scene)
    rng = random.Random((1000 * object_id) + angle + (700 if query else 0))
    for index in range(35):
        x, y = rng.randrange(SIDE), rng.randrange(SIDE)
        hue = tuple(max(0, min(255, c + rng.randrange(-85, 86))) for c in (red, green, blue))
        width, height = rng.randrange(10, 95), rng.randrange(10, 95)
        if index % 2:
            draw.ellipse((x, y, x + width, y + height), fill=hue)
        else:
            draw.rectangle((x, y, x + width, y + height), fill=hue)

    x = (SIDE - foreground.width) // 2 + (56 if query else 0)
    y = (SIDE - foreground.height) // 2 - (57 if query else 0)
    scene.paste(foreground, (x, y), foreground)
    # A manually confirmed box around the visible object with four pixels of context.
    crop = scene.crop((x - 4, y - 4, x + foreground.width + 4, y + foreground.height + 4))
    prefix = output / ("query" if query else "gallery")
    full_path = prefix / f"{object_id}-{angle}-full.jpg"
    crop_path = prefix / f"{object_id}-{angle}-crop.jpg"
    scene.save(full_path, quality=92)
    crop.save(crop_path, quality=92)
    return full_path, crop_path


def embed(runner, model, image):
    command = ["dotnet", str(runner), str(image)]
    if model is not None:
        command.extend(("--model", str(model)))
    completed = subprocess.run(command, capture_output=True, text=True, timeout=120, check=False)
    if completed.returncode:
        raise RuntimeError(f"DinoVision failed for {image.name}: {completed.stderr.strip()}")
    result = json.loads(completed.stdout)
    vector = np.asarray(result["embedding"], dtype=np.float64)
    if vector.shape != (1024,) or not np.all(np.isfinite(vector)) or np.linalg.norm(vector) == 0:
        raise ValueError(f"Invalid embedding for {image.name}")
    return vector / np.linalg.norm(vector)


def evaluate(archive_path, runner, model, output):
    output.mkdir(parents=True)
    (output / "gallery").mkdir()
    (output / "query").mkdir()
    with zipfile.ZipFile(archive_path) as archive:
        gallery_paths = [compose(archive, object_id, 0, False, output) for object_id in GALLERY]
        query_paths = [compose(archive, object_id, angle, True, output) for object_id, angle in QUERIES]

    ranks = []
    for variant, label in enumerate(("full", "crop")):
        gallery = np.stack([embed(runner, model, paths[variant]) for paths in gallery_paths])
        variant_ranks = []
        for (object_id, angle), paths in zip(QUERIES, query_paths, strict=True):
            query = embed(runner, model, paths[variant])
            scores = gallery @ query
            ordered = sorted(range(len(GALLERY)), key=lambda position: (-scores[position], GALLERY[position]))
            rank = next(index for index, position in enumerate(ordered, 1) if GALLERY[position] == object_id)
            variant_ranks.append(rank)
            print(f"{label} object={object_id} angle={angle} rank={rank}", flush=True)
        ranks.append(variant_ranks)

    result = {
        "gallery": GALLERY,
        "queries": [
            {"object_id": object_id, "angle": angle, "full_rank": full, "crop_rank": crop}
            for (object_id, angle), full, crop in zip(QUERIES, *ranks, strict=True)
        ],
        "top_ten": {label: sum(rank <= 10 for rank in values) for label, values in zip(("full", "crop"), ranks, strict=True)},
    }
    (output / "quality-results.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(result["top_ten"]), flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archive", type=Path, required=True, help="Official COIL-100 zip archive")
    parser.add_argument("--runner", type=Path, required=True, help="Built DinoVision.dll")
    parser.add_argument("--model", type=Path, help="Override the DinoVision model directory")
    parser.add_argument("--output", type=Path, required=True, help="New directory for fixtures and metrics")
    args = parser.parse_args()
    evaluate(args.archive, args.runner, args.model, args.output)
