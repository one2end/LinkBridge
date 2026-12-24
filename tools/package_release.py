#!/usr/bin/env python3
"""Assemble and validate LinkBridge release assets.

The script only packages artifacts that have already been built and tested:

    python tools/package_release.py windows --out release
    python tools/package_release.py macos --out release --mac-zip dist/mac-only/LinkBridge-Mac.zip
    python tools/package_release.py finalize --out release --tag v1.0.0
    python tools/package_release.py verify-tests --out release

`finalize` adds the source snapshot and SHA256SUMS. It rejects stale or
mismatched packages, such as a macOS zip whose Info.plist has another version.
"""

from __future__ import annotations

import argparse
import hashlib
import plistlib
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]

WINDOWS_ZIP = "LinkBridge-Windows.zip"
WINDOWS_TESTS_ZIP = "LinkBridge-Windows-Tests.zip"
MAC_ZIP = "LinkBridge-Mac.zip"
SOURCE_ZIP = "LinkBridge-Source.zip"
CHECKSUM_FILE = "SHA256SUMS"

WINDOWS_DLLS = (
    "Microsoft.Web.WebView2.Core.dll",
    "Microsoft.Web.WebView2.WinForms.dll",
    "WebView2Loader.dll",
)
WINDOWS_REQUIRED = frozenset(
    ("LinkBridge.exe", "web/index.html") + WINDOWS_DLLS
)
TESTS_REQUIRED = frozenset(("Test.exe", "ReverseInputTest.exe") + WINDOWS_DLLS)
MAC_PLIST = "LinkBridge.app/Contents/Info.plist"
MAC_BINARY = "LinkBridge.app/Contents/MacOS/LinkBridge"
SOURCE_REQUIRED = (
    "VERSION",
    "README.md",
    "CHANGELOG.md",
    "Build.cmd",
    "Build.command",
    ".github/workflows/ci.yml",
    ".github/workflows/release.yml",
    "tools/package_release.py",
    "Windows/lib/Microsoft.Web.WebView2.Core.dll",
    "Mac/libusb-1.0.27.tar.bz2",
)
MACHO_MAGICS = {
    b"\xfe\xed\xfa\xce",
    b"\xfe\xed\xfa\xcf",
    b"\xce\xfa\xed\xfe",
    b"\xcf\xfa\xed\xfe",
    b"\xca\xfe\xba\xbe",
    b"\xbe\xba\xfe\xca",
}


class ReleaseError(Exception):
    """A release invariant was not met."""


def require(condition: bool, message: str) -> None:
    if not condition:
        raise ReleaseError(message)


def read_text(path: Path) -> str:
    try:
        return path.read_text(encoding="utf-8-sig")
    except OSError as exc:
        raise ReleaseError(f"cannot read {path}: {exc}") from exc


def sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def expected_version() -> str:
    version = read_text(ROOT / "VERSION").strip()
    if not re.fullmatch(r"\d+\.\d+\.\d+", version):
        raise ReleaseError(f"VERSION must be a three-part version, got {version!r}")
    return version


def check_version() -> str:
    """Check every user-visible version marker against VERSION."""

    version = expected_version()

    readme = read_text(ROOT / "README.md").splitlines()
    first_line = readme[0].strip() if readme else ""
    require(
        first_line == f"# LinkBridge {version}",
        f"README.md title must be '# LinkBridge {version}', got {first_line!r}",
    )

    html = read_text(ROOT / "Windows" / "web" / "index.html")
    marker = f'class="ver">v{version}</span>'
    require(
        marker in html,
        f"Windows/web/index.html must contain the version badge {marker!r}",
    )

    build_sh = read_text(ROOT / "Mac" / "build.sh")
    for key in ("CFBundleVersion", "CFBundleShortVersionString"):
        match = re.search(
            rf"<key>{re.escape(key)}</key><string>([^<]+)</string>", build_sh
        )
        require(match is not None, f"Mac/build.sh has no {key} in its Info.plist")
        require(
            match.group(1) == version,
            f"Mac/build.sh {key} is {match.group(1)!r}, expected {version!r}",
        )

    return version


def open_zip(path: Path) -> zipfile.ZipFile:
    require(path.is_file(), f"missing release input: {path}")
    try:
        return zipfile.ZipFile(path)
    except (OSError, zipfile.BadZipFile) as exc:
        raise ReleaseError(f"{path} is not a readable zip: {exc}") from exc


def validate_zip_integrity(path: Path) -> None:
    with open_zip(path) as archive:
        broken = archive.testzip()
        require(broken is None, f"{path} contains a corrupt entry: {broken}")


def validate_windows_zip(path: Path, version: str) -> None:
    with open_zip(path) as archive:
        broken = archive.testzip()
        require(broken is None, f"{path.name} contains a corrupt entry: {broken}")
        names = set(archive.namelist())
        missing = WINDOWS_REQUIRED - names
        require(
            not missing,
            f"{path.name} is missing {', '.join(sorted(missing))}",
        )
        exe = archive.read("LinkBridge.exe")
        require(exe.startswith(b"MZ"), f"{path.name} LinkBridge.exe is not a PE file")
        html = archive.read("web/index.html").decode("utf-8-sig")
        marker = f'class="ver">v{version}</span>'
        require(
            marker in html,
            f"{path.name} has a Windows UI for another version (wanted {marker!r})",
        )


def validate_tests_zip(path: Path) -> None:
    with open_zip(path) as archive:
        broken = archive.testzip()
        require(broken is None, f"{path.name} contains a corrupt entry: {broken}")
        names = set(archive.namelist())
        missing = TESTS_REQUIRED - names
        require(
            not missing,
            f"{path.name} is missing {', '.join(sorted(missing))}",
        )
        for name in TESTS_REQUIRED:
            require(
                archive.read(name).startswith(b"MZ"),
                f"{path.name} {name} is not a PE file",
            )


def validate_mac_zip(path: Path, version: str) -> None:
    with open_zip(path) as archive:
        broken = archive.testzip()
        require(broken is None, f"{path.name} contains a corrupt entry: {broken}")
        names = set(archive.namelist())
        require(MAC_PLIST in names, f"{path.name} has no Info.plist")
        require(MAC_BINARY in names, f"{path.name} has no app executable")
        try:
            info = plistlib.loads(archive.read(MAC_PLIST))
        except Exception as exc:  # plistlib raises several parser-specific errors
            raise ReleaseError(f"{path.name} has an unreadable Info.plist: {exc}") from exc
        require(
            info.get("CFBundleExecutable") == "LinkBridge",
            f"{path.name} CFBundleExecutable is not LinkBridge",
        )
        for key in ("CFBundleShortVersionString", "CFBundleVersion"):
            actual = str(info.get(key, ""))
            require(
                actual == version,
                f"{path.name} {key} is {actual!r}, expected {version!r} "
                "(is this a stale macOS build?)",
            )
        binary = archive.read(MAC_BINARY)
        require(binary[:4] in MACHO_MAGICS, f"{path.name} app executable is not Mach-O")
        require(len(binary) > 10_000, f"{path.name} app executable is unexpectedly small")


def zip_files(destination: Path, entries: list[tuple[str, Path]]) -> None:
    destination.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(
        destination, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9
    ) as archive:
        for arcname, source in entries:
            require(source.is_file(), f"missing file to package: {source}")
            archive.write(source, arcname)


def build_windows(out_dir: Path) -> None:
    version = check_version()
    built = ROOT / "dist" / "windows-only"
    exe = built / "LinkBridge.exe"
    require(exe.is_file(), f"missing {exe}; run Build.cmd first")

    # Refuse to package a mix of old and new build inputs.
    built_web = built / "web" / "index.html"
    source_web = ROOT / "Windows" / "web" / "index.html"
    require(built_web.is_file(), f"missing {built_web}; run Build.cmd first")
    require(
        built_web.read_bytes() == source_web.read_bytes(),
        "stale build: dist/windows-only/web/index.html differs from Windows/web/index.html; "
        "run Build.cmd again",
    )
    dll_sources: list[tuple[str, Path]] = []
    for dll in WINDOWS_DLLS:
        source = ROOT / "Windows" / "lib" / dll
        packaged_build = built / dll
        require(source.is_file(), f"missing Windows dependency: {source}")
        require(packaged_build.is_file(), f"missing {packaged_build}; run Build.cmd first")
        require(
            sha256(source) == sha256(packaged_build),
            f"stale build: dist/windows-only/{dll} differs from Windows/lib/{dll}",
        )
        dll_sources.append((dll, source))

    out_dir.mkdir(parents=True, exist_ok=True)
    windows_zip = out_dir / WINDOWS_ZIP
    zip_files(
        windows_zip,
        [
            ("LinkBridge.exe", exe),
            *dll_sources,
            ("web/index.html", built_web),
        ],
    )
    tests_zip = out_dir / WINDOWS_TESTS_ZIP
    zip_files(
        tests_zip,
        [
            ("Test.exe", built / "Test.exe"),
            ("ReverseInputTest.exe", built / "ReverseInputTest.exe"),
            *dll_sources,
        ],
    )
    validate_windows_zip(windows_zip, version)
    validate_tests_zip(tests_zip)
    print(f"OK {windows_zip} ({windows_zip.stat().st_size} bytes)")
    print(f"OK {tests_zip} ({tests_zip.stat().st_size} bytes)")


def build_macos(out_dir: Path, mac_zip: Path) -> None:
    version = check_version()
    validate_mac_zip(mac_zip, version)
    out_dir.mkdir(parents=True, exist_ok=True)
    destination = out_dir / MAC_ZIP
    if mac_zip.resolve() != destination.resolve():
        shutil.copyfile(mac_zip, destination)
    validate_mac_zip(destination, version)
    print(f"OK {destination} ({destination.stat().st_size} bytes, version {version})")


def git_output(*args: str) -> str:
    try:
        return subprocess.check_output(
            ["git", "-C", str(ROOT), *args],
            text=True,
            encoding="utf-8",
            stderr=subprocess.PIPE,
        )
    except FileNotFoundError as exc:
        raise ReleaseError("git is required to create the source archive") from exc
    except subprocess.CalledProcessError as exc:
        raise ReleaseError(f"git {' '.join(args)} failed: {exc.stderr.strip()}") from exc


def validate_source_zip(path: Path, version: str, tracked: list[str]) -> None:
    with open_zip(path) as archive:
        broken = archive.testzip()
        require(broken is None, f"{path.name} contains a corrupt entry: {broken}")
        names = archive.namelist()
        missing = [name for name in SOURCE_REQUIRED if name not in names]
        require(not missing, f"{path.name} is missing {', '.join(missing)}")
        forbidden = [
            name
            for name in names
            if name.startswith((".workbuddy/", "dist/", "release/"))
            or name.endswith((".exe", ".dll"))
            and not name.startswith("Windows/lib/")
        ]
        require(
            not forbidden,
            f"{path.name} contains generated or internal files: {', '.join(forbidden[:5])}",
        )
        archived = [name for name in names if not name.endswith("/")]
        require(
            archived == tracked,
            "LinkBridge-Source.zip does not match the tracked files at this commit",
        )
        packed_version = archive.read("VERSION").decode("utf-8-sig").strip()
        require(
            packed_version == version,
            f"{path.name} VERSION is {packed_version!r}, expected {version!r}",
        )


def build_source_zip(destination: Path, version: str) -> None:
    status = git_output("status", "--porcelain").strip()
    require(
        not status,
        "working tree is dirty; commit and tag the release before finalizing "
        "(git status must be clean)",
    )
    tracked = [name for name in git_output("ls-files", "-z").split("\0") if name]
    require(tracked, "git ls-files returned no tracked files")
    for name in tracked:
        require((ROOT / name).is_file(), f"tracked file is missing from the working tree: {name}")
    destination.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(
        destination, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9
    ) as archive:
        for name in tracked:
            archive.write(ROOT / name, arcname=name)
    validate_source_zip(destination, version, tracked)


def write_checksums(out_dir: Path) -> Path:
    assets = sorted((MAC_ZIP, SOURCE_ZIP, WINDOWS_TESTS_ZIP, WINDOWS_ZIP))
    checksums = out_dir / CHECKSUM_FILE
    with checksums.open("w", encoding="utf-8", newline="\n") as stream:
        for name in assets:
            artifact = out_dir / name
            require(artifact.is_file(), f"missing release asset: {artifact}")
            stream.write(f"{sha256(artifact)}  {name}\n")
    return checksums


def validate_checksums(out_dir: Path) -> None:
    lines = read_text(out_dir / CHECKSUM_FILE).splitlines()
    expected_names = sorted((MAC_ZIP, SOURCE_ZIP, WINDOWS_TESTS_ZIP, WINDOWS_ZIP))
    actual_names: list[str] = []
    for line in lines:
        match = re.fullmatch(r"([0-9a-f]{64})  (.+)", line)
        require(match is not None, f"malformed SHA256SUMS line: {line!r}")
        digest, name = match.groups()
        actual_names.append(name)
        require(
            sha256(out_dir / name) == digest,
            f"SHA256SUMS mismatch for {name}",
        )
    require(actual_names == expected_names, "SHA256SUMS lists unexpected assets")


def verify_tests(out_dir: Path) -> None:
    """Extract the Windows tests zip alone and run its executables.

    This catches package omissions that a normal build/test run cannot see:
    the executable may load an assembly only when a particular code path is
    exercised, so running from the extracted archive (with no dist DLLs beside
    it) is the acceptance check for the standalone tests asset.
    """

    tests_zip = out_dir / WINDOWS_TESTS_ZIP
    validate_tests_zip(tests_zip)
    with tempfile.TemporaryDirectory(prefix="linkbridge-tests-") as temp_dir:
        with open_zip(tests_zip) as archive:
            archive.extractall(temp_dir)
        for exe in ("Test.exe", "ReverseInputTest.exe"):
            try:
                result = subprocess.run(
                    [str(Path(temp_dir) / exe)],
                    cwd=temp_dir,
                    stdout=subprocess.PIPE,
                    stderr=subprocess.STDOUT,
                    timeout=180,
                    text=True,
                    errors="replace",
                    check=False,
                )
            except (OSError, subprocess.TimeoutExpired) as exc:
                raise ReleaseError(f"could not run extracted {exe}: {exc}") from exc
            if result.returncode != 0:
                tail = "\n".join(result.stdout.splitlines()[-20:])
                raise ReleaseError(
                    f"standalone {exe} failed with exit {result.returncode}:\n{tail}"
                )
            ok_lines = sum(1 for line in result.stdout.splitlines() if line.startswith("OK "))
            print(f"OK standalone {exe}: exit=0, checks={ok_lines}")


def finalize(out_dir: Path, tag: str | None) -> None:
    version = check_version()
    if tag is not None:
        require(
            tag == f"v{version}",
            f"release tag {tag!r} does not match VERSION (expected v{version})",
        )
    for name in (MAC_ZIP, WINDOWS_ZIP, WINDOWS_TESTS_ZIP):
        require((out_dir / name).is_file(), f"missing release asset: {out_dir / name}")
    validate_mac_zip(out_dir / MAC_ZIP, version)
    validate_windows_zip(out_dir / WINDOWS_ZIP, version)
    validate_tests_zip(out_dir / WINDOWS_TESTS_ZIP)
    source_zip = out_dir / SOURCE_ZIP
    build_source_zip(source_zip, version)
    write_checksums(out_dir)
    validate_checksums(out_dir)
    for name in (MAC_ZIP, SOURCE_ZIP, WINDOWS_TESTS_ZIP, WINDOWS_ZIP):
        print(f"OK {name}  sha256={sha256(out_dir / name)}")
    print(f"OK {out_dir / CHECKSUM_FILE}")


def parse_args(argv: list[str]) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)

    windows = commands.add_parser("windows", help="package built Windows artifacts")
    windows.add_argument("--out", type=Path, default=ROOT / "release")

    macos = commands.add_parser("macos", help="validate and copy a built macOS app zip")
    macos.add_argument("--out", type=Path, default=ROOT / "release")
    macos.add_argument(
        "--mac-zip",
        type=Path,
        default=ROOT / "dist" / "mac-only" / MAC_ZIP,
        help="macOS zip produced by `bash Mac/build.sh test`",
    )

    finalize_parser = commands.add_parser(
        "finalize", help="add source zip and SHA256SUMS, then validate all assets"
    )
    finalize_parser.add_argument("--out", type=Path, default=ROOT / "release")
    finalize_parser.add_argument("--tag", help="release tag, for example v1.0.0")

    verify = commands.add_parser(
        "verify-tests", help="extract the Windows tests zip alone and run its executables"
    )
    verify.add_argument("--out", type=Path, default=ROOT / "release")

    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(sys.argv[1:] if argv is None else argv)
    try:
        if args.command == "windows":
            build_windows(args.out)
        elif args.command == "macos":
            build_macos(args.out, args.mac_zip)
        elif args.command == "finalize":
            finalize(args.out, args.tag)
        elif args.command == "verify-tests":
            verify_tests(args.out)
        else:  # pragma: no cover - argparse enforces the choices
            raise ReleaseError(f"unknown command: {args.command}")
    except ReleaseError as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
