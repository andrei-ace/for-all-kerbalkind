"""Export the static GitHub Pages showcase and its compact KSP install archive."""

import argparse
import shutil
from hashlib import sha256
from html.parser import HTMLParser
from pathlib import Path
from posixpath import relpath
from tempfile import TemporaryDirectory
from urllib.parse import unquote, urlsplit
from zipfile import ZIP_DEFLATED, ZipFile


ROOT = Path(__file__).resolve().parents[1]
PAGES_BASE = "https://andrei-ace.github.io/for-all-kerbalkind/"
MEDIA = {
    "jamestown-daylight.jpg": "docs/models/s2-expansion-ksp-outpost.jpg",
    "pathfinder-ignition.jpg": "docs/models/s2-pathfinder-ksp-nerva.jpg",
    "pathfinder-runway.jpg": "docs/models/s2-pathfinder-ksp-landing.jpg",
    "carrier.jpg": "docs/models/s2-air-launch-ksp-flight.jpg",
    "outpost.jpg": "docs/models/s2-expansion-outpost.jpg",
    "sea-dragon.jpg": "site/sea-dragon-launch.jpg",
    "season-1.jpg": "docs/season-1-in-ksp.jpg",
    "season-1.mp4": "docs/season-1-in-ksp.mp4",
    "season-2.jpg": "docs/season-2-in-ksp.jpg",
    "season-2.mp4": "docs/season-2-in-ksp.mp4",
    "landing-radar.jpg": "docs/models/s2-lsam-radar.jpg",
    "yard-assembly-console.png": "site/yard-assembly-console.png",
}
DEMOS = "demos/season-2/"
GAMEPLAY = ("GameData/FAMSeasons/", "Ships/", "saves/scenarios/", DEMOS)


def game_archive(release, site):
    output = site / "assets/FAMSeasons.zip"
    demos = site / DEMOS
    demos.mkdir(parents=True)
    with ZipFile(release) as published:
        names = [name for name in published.namelist() if name.startswith(GAMEPLAY) and not name.endswith("/")]
        scenarios = [name for name in names if Path(name).parent.as_posix() == "saves/scenarios" and name.endswith(".sfs")]
        if len(scenarios) != 8 or "GameData/FAMSeasons/Plugins/FAMSeasons.dll" not in names:
            raise ValueError(f"{release} must contain both seasons of the current playable release")
        with ZipFile(output, "w", compression=ZIP_DEFLATED) as playable:
            for name in names:
                data = published.read(name)
                playable.writestr(published.getinfo(name), data)
                if name.startswith(DEMOS) and name.endswith(".sfs"):
                    (demos / Path(name).name).write_bytes(data)
            playable.write(ROOT / "site/install.txt", "Install.txt")
    with ZipFile(output) as playable:
        damaged = playable.testzip()
        if damaged is not None:
            raise ValueError(f"Damage in the Pages download: {damaged}")


def check_links(site, root=None):
    class Links(HTMLParser):
        def __init__(self):
            super().__init__()
            self.ids = set()
            self.links = set()

        def handle_starttag(self, tag, attributes):
            attrs = dict(attributes)
            if attrs.get("id"):
                self.ids.add(attrs["id"])
            self.links.update(attrs[key] for key in ("href", "src", "poster", "data-poster") if attrs.get(key))

    site = site.resolve()
    root = root.resolve() if root else site
    page = site / "index.html"
    parsed = Links()
    parsed.feed(page.read_text(encoding="utf-8"))
    broken = []
    for link in sorted(parsed.links):
        target = urlsplit(link)
        if target.scheme or target.netloc:
            continue
        file = (site / unquote(target.path)).resolve() if target.path else page
        if file.is_dir():
            file /= "index.html"
        if not file.is_relative_to(root) or not file.is_file() or (
            file == page and target.fragment and unquote(target.fragment) not in parsed.ids
        ):
            broken.append(link)
    if broken:
        raise ValueError("Unresolved showcase links: " + ", ".join(broken))


def build(output, release):
    if output.exists():
        raise FileExistsError(f"Choose a new website export directory: {output}")
    output.parent.mkdir(parents=True, exist_ok=True)
    with TemporaryDirectory(dir=output.parent) as temp:
        page = Path(temp) / "pages"
        assets = page / "assets"
        assets.mkdir(parents=True)
        for name in ("styles.css", "archive.js", "install.txt"):
            shutil.copyfile(ROOT / "site" / name, page / name)
        # The editable page opens directly from the repository. Map those URLs
        # to the portable assets and compact download in the Pages export.
        html = (ROOT / "site/index.html").read_text(encoding="utf-8")
        for filename, source in MEDIA.items():
            shutil.copyfile(ROOT / source, assets / filename)
            html = html.replace(f'"{relpath(source, "site")}"', f'"assets/{filename}"')
        game_archive(release, page)
        html = html.replace(f'"{PAGES_BASE}', '"')
        for name in ("styles.css", "archive.js", "assets/FAMSeasons.zip", *(f"assets/{file}" for file in MEDIA)):
            digest = sha256((page / name).read_bytes()).hexdigest()[:12]
            html = html.replace(f'"{name}"', f'"{name}?v={digest}"')
        (page / "index.html").write_text(html, encoding="utf-8")
        (page / ".nojekyll").touch()
        check_links(page)
        page.rename(output)
    print(output)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--release", type=Path, default=ROOT / "dist/FAMSeasons.zip")
    args = parser.parse_args()
    build(args.output.resolve(), args.release.resolve())
