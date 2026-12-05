"""Portable ZIP handling and reproducible file hashes (standard library only)."""
import hashlib
from pathlib import Path, PurePosixPath
import shutil
import zipfile


def sha256(path):
    digest = hashlib.sha256()
    with Path(path).open("rb") as handle:
        for block in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def extract_portable(archive_path, destination):
    root = Path(destination).resolve()
    root.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(archive_path) as archive:
        planned, seen = [], set()
        for info in archive.infolist():
            name = info.filename.replace("\\", "/")
            parts = PurePosixPath(name).parts
            if not parts or name.startswith("/") or ".." in parts or any(":" in p for p in parts):
                raise ValueError(f"Invalid ZIP path: {info.filename!r}")
            target = root.joinpath(*parts).resolve()
            if not target.is_relative_to(root) or target in seen:
                raise ValueError(f"Unsafe or duplicate ZIP path: {info.filename!r}")
            seen.add(target)
            planned.append((info, target, name.endswith("/")))
        for info, target, directory in planned:
            if directory:
                target.mkdir(parents=True, exist_ok=True)
            else:
                target.parent.mkdir(parents=True, exist_ok=True)
                with archive.open(info) as source, target.open("wb") as output:
                    shutil.copyfileobj(source, output)
    return root


def find_package(root):
    candidates = sorted(Path(root).rglob("dataset_manifest.json"))
    candidates = [p.parent for p in candidates if (p.parent / "train.py").is_file()]
    if len(candidates) != 1:
        raise RuntimeError(f"Expected one V5 package, found {len(candidates)} under {root}")
    return candidates[0]


def zip_directory(source, destination):
    source, destination = Path(source), Path(destination)
    with zipfile.ZipFile(destination, "w", zipfile.ZIP_DEFLATED) as archive:
        for path in sorted(source.rglob("*")):
            if path.is_file() and "__pycache__" not in path.parts and path.resolve() != destination.resolve():
                archive.write(path, path.relative_to(source).as_posix())
    return destination
