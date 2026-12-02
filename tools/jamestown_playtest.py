"""Refresh the isolated Jamestown playtest without replacing a player's saved flight."""

import argparse
import fcntl
import hashlib
import os
from pathlib import Path
import subprocess
from tempfile import NamedTemporaryFile
from zipfile import ZipFile

from install_local import DIST, RELEASE, install
from season2_scenarios import EXPANSION, YARD_ASSEMBLY


SHELF_CHAPTER = "Jamestown Expansion - Polar Shelf"
PRACTICE = {
    "Jamestown - Polar Rover": "Jamestown - Rover Driving",
    "Jamestown - Polar Refueling": "Jamestown - Surface Refueling",
}


def publish(path, data, check):
    if path.is_file() and path.read_bytes() == data:
        return
    if check:
        raise ValueError(f"Playtest file differs from its source: {path}")
    path.parent.mkdir(parents=True, exist_ok=True)
    with NamedTemporaryFile(dir=path.parent, delete=False) as staged:
        staged.write(data)
    os.replace(staged.name, path)


def titled(data, old, new):
    title = f"    Title = {old}\n".encode()
    if data.count(title) != 1:
        raise ValueError(f"Cannot identify the title of {old}")
    return data.replace(title, f"    Title = {new}\n".encode(), 1)


def sandbox_slot(saves, name, data, check):
    slot = saves / name
    publish(slot / "Start on the shelf.sfs", data, check)
    # KSP writes persistent.sfs on every save. Seed it once, including on later installs.
    if not (slot / "persistent.sfs").exists():
        publish(slot / "persistent.sfs", data, check)


def sync(playtest, check):
    game = playtest / "game"
    archive = DIST / RELEASE
    initial = archive.stat()
    install(game, check=check)
    saves = game / "saves"
    # KSP gives existing scenario progress precedence over a replaced template. A distinct
    # scenario name allows the old landing and a clean start to coexist in the same menu.
    scenarios = saves / "scenarios"
    source = (scenarios / (EXPANSION + ".sfs")).read_bytes()
    publish(scenarios / (SHELF_CHAPTER + ".sfs"), titled(source, EXPANSION, SHELF_CHAPTER), check)
    banners = scenarios / "banners"
    publish(banners / (SHELF_CHAPTER + ".png"), (banners / (EXPANSION + ".png")).read_bytes(), check)
    with ZipFile(archive) as release:
        publish(scenarios / (YARD_ASSEMBLY + ".sfs"), release.read(f"demos/season-2/{YARD_ASSEMBLY}.sfs"), check)
        publish(banners / (YARD_ASSEMBLY + ".png"), (banners / (EXPANSION + ".png")).read_bytes(), check)
        for title, source_name in PRACTICE.items():
            template = release.read(f"demos/season-2/{source_name}.sfs")
            sandbox_slot(saves, title, titled(template, source_name, title), check)
    # A local, flown checkpoint supplies the real wheel and landing-foot poses at the hall.
    hall_practice = playtest / "Jamestown - Power Hall Pickup.sfs"
    if hall_practice.is_file():
        sandbox_slot(saves, hall_practice.stem, hall_practice.read_bytes(), check)
    with archive.open("rb") as stream:
        digest = hashlib.sha256()
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    final = archive.stat()
    if not os.path.samestat(initial, final) or initial.st_mtime_ns != final.st_mtime_ns:
        raise RuntimeError("The release changed during installation. Reopen Play Jamestown to finish updating.")
    receipt = f"KSP 1.12.5 Jamestown playtest\n{game}\n{archive}\nSHA-256 {digest.hexdigest()}\n"
    publish(playtest / "build.txt", receipt.encode(), check)
    print(f"Jamestown playtest verified at {game} ({digest.hexdigest()[:12]})", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("playtest", type=Path)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--install-only", action="store_true")
    mode.add_argument("--check", action="store_true")
    args = parser.parse_args()
    playtest = args.playtest.resolve()
    game = playtest / "game"
    binary = game / "KSP.app/Contents/MacOS/KSP"
    if not binary.is_file():
        parser.error(f"KSP is missing at {binary}")
    with (playtest / ".playtest.lock").open("a") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            if args.check or args.install_only:
                parser.exit(1, "The Jamestown playtest is in use. Close it before checking or updating the install.\n")
            print("This Jamestown playtest is already open or updating.")
            return
        sync(playtest, args.check)
        if not (args.check or args.install_only):
            subprocess.run([binary, "-screen-fullscreen", "0", "-logFile", game / "Jamestown Playtest.log"],
                           cwd=game, check=True)


if __name__ == "__main__":
    main()
