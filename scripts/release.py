"""Release build for Switch Save Extractor.

Sets <Version> in the app's csproj from RELEASE_VERSION (e.g. 1.2.0), runs the
tests, publishes a single-file self-contained win-x64 exe and copies it to
dist/SwitchSaveExtractor.exe.
"""
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
CSPROJ = ROOT / "src" / "SwitchSaveExtractor" / "SwitchSaveExtractor.csproj"
PUBLISH = ROOT / "build" / "publish"
DIST = ROOT / "dist"


def find_dotnet() -> str:
    exe = shutil.which("dotnet")
    if exe:
        return exe
    for cand in (
        Path(os.environ.get("ProgramFiles", r"C:\Program Files")) / "dotnet" / "dotnet.exe",
        Path.home() / ".dotnet" / "dotnet.exe",
    ):
        if cand.is_file():
            return str(cand)
    sys.exit("dotnet SDK not found (install the .NET 8 SDK)")


def set_version(version: str) -> None:
    if not re.fullmatch(r"\d+\.\d+\.\d+(\.\d+)?", version):
        sys.exit(f"RELEASE_VERSION must look like 1.2.0, got {version!r}")
    raw = CSPROJ.read_bytes()
    bom = raw.startswith(b"\xef\xbb\xbf")
    text = raw.decode("utf-8-sig")
    new, n = re.subn(r"<Version>[^<]*</Version>", f"<Version>{version}</Version>", text, count=1)
    if n != 1:
        sys.exit(f"No <Version> element found in {CSPROJ}")
    CSPROJ.write_bytes((b"\xef\xbb\xbf" if bom else b"") + new.encode("utf-8"))
    print(f"Version set to {version}")


def run(*args: str) -> None:
    print(">", " ".join(args), flush=True)
    subprocess.run(args, cwd=ROOT, check=True)


def main() -> None:
    version = os.environ.get("RELEASE_VERSION", "").strip()
    if version:
        set_version(version)
    else:
        print("RELEASE_VERSION not set; building with the current version")

    dotnet = find_dotnet()
    run(dotnet, "test", "-c", "Release")

    if PUBLISH.exists():
        shutil.rmtree(PUBLISH)
    run(dotnet, "publish", str(CSPROJ), "-c", "Release", "-r", "win-x64", "-o", str(PUBLISH))

    DIST.mkdir(exist_ok=True)
    src = PUBLISH / "SwitchSaveExtractor.exe"
    dst = DIST / "SwitchSaveExtractor.exe"
    shutil.copy2(src, dst)
    print(f"Built {dst.relative_to(ROOT)} ({dst.stat().st_size / 1e6:.1f} MB)")


if __name__ == "__main__":
    main()
