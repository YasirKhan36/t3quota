#!/usr/bin/env python3
"""Render and verify signed Sparkle appcast feeds for t3quota macOS releases."""

from __future__ import annotations

import argparse
import base64
import binascii
from pathlib import Path
import plistlib
import re
import subprocess
import sys
from urllib.parse import urlsplit
import xml.etree.ElementTree as ET


REPO = "YasirKhan36/t3quota"
RELEASES = f"https://github.com/{REPO}/releases"
PRODUCTION_FEED = f"{RELEASES}/latest/download/appcast.xml"
SPARKLE = "http://www.andymatuschak.org/xml-namespaces/sparkle"
ET.register_namespace("sparkle", SPARKLE)


def sparkle(name: str) -> str:
    return f"{{{SPARKLE}}}{name}"


def run(*args, **kwargs):
    return subprocess.run(args, check=True, **kwargs)


def signed_value(value: str, length: int) -> bytes:
    try:
        decoded = base64.b64decode(value, validate=True)
    except (binascii.Error, ValueError):
        raise ValueError("Invalid Sparkle EdDSA material") from None
    if len(decoded) != length or base64.b64encode(decoded).decode() != value:
        raise ValueError("Invalid Sparkle EdDSA material")
    return decoded


def integer_build(value) -> int:
    if not isinstance(value, str) or re.fullmatch(r"[1-9][0-9]*", value) is None:
        raise ValueError(f"Invalid positive integer bundle build: {value!r}")
    return int(value)


def validate_candidate(info_path: Path, feed: str, public_key: str) -> dict:
    with info_path.open("rb") as file:
        info = plistlib.load(file)
    integer_build(info.get("CFBundleVersion"))
    policy = {
        "CFBundleIdentifier": "local.t3quota",
        "SUFeedURL": feed,
        "SUPublicEDKey": public_key,
        "SUEnableAutomaticChecks": True,
        "SUAutomaticallyUpdate": False,
        "SUAllowsAutomaticUpdates": False,
        "SUEnableSystemProfiling": False,
        "SUVerifyUpdateBeforeExtraction": True,
        "SURequireSignedFeed": True,
        "SUSignedFeedFailureExpirationInterval": 0,
    }
    for key, expected in policy.items():
        configured = info.get(key)
        if type(configured) is not type(expected) or configured != expected:
            raise ValueError(f"Candidate has incorrect {key} in Info.plist")
    return info


class Signer:
    def __init__(self, distribution: Path, account: str | None, key_file: Path | None):
        self.distribution = distribution
        self.account = account
        self.key_file = key_file

    def verify_key(self, expected: str) -> None:
        signed_value(expected, 32)
        if self.key_file is None:
            actual = run(
                self.distribution / "bin/generate_keys",
                "--account",
                self.account or "t3quota",
                "-p",
                capture_output=True,
                text=True,
            ).stdout.strip()
        else:
            helper = Path(__file__).with_name("test-sparkle-key.swift")
            actual = run("xcrun", "swift", helper, self.key_file, capture_output=True, text=True).stdout.strip()
        if actual != expected:
            raise ValueError("Sparkle signing key does not match the candidate public key")

    def tool(self, *args) -> str:
        key_args = ["--ed-key-file", self.key_file] if self.key_file else ["--account", self.account or "t3quota"]
        return run(
            self.distribution / "bin/sign_update",
            *key_args,
            *args,
            capture_output=True,
            text=True,
        ).stdout.strip()

    def verify_feed(self, path: Path) -> ET.Element:
        self.tool("--verify", path)
        return ET.parse(path).getroot()

    def verify_zip(self, archive: Path, enclosure: ET.Element) -> None:
        signature = enclosure.attrib[sparkle("edSignature")]
        signed_value(signature, 64)
        if enclosure.get("length") != str(archive.stat().st_size):
            raise ValueError("Update ZIP length does not match its signed enclosure")
        self.tool("--verify", archive, signature)


def archive_url(tag: str, name: str, feed: str) -> str:
    if feed == PRODUCTION_FEED:
        return f"{RELEASES}/download/{tag}/{name}"
    return f"{feed.rsplit('/', 1)[0]}/{name}"


def render_feed(info: dict, archive: Path, outfile: Path, notes: str, signer: Signer, tag: str | None = None) -> None:
    version = info["CFBundleShortVersionString"]
    release_tag = tag or f"v{version}"
    signature = signer.tool("-p", archive)
    signed_value(signature, 64)

    rss = ET.Element("rss", version="2.0")
    channel = ET.SubElement(rss, "channel")
    ET.SubElement(channel, "title").text = "t3quota"
    ET.SubElement(channel, "link").text = info["SUFeedURL"]
    ET.SubElement(channel, "description").text = "t3quota updates"

    item = ET.SubElement(channel, "item")
    ET.SubElement(item, "title").text = f"t3quota {version}"
    ET.SubElement(item, "link").text = f"{RELEASES}/tag/{release_tag}"
    ET.SubElement(item, "description").text = notes
    ET.SubElement(item, sparkle("version")).text = info["CFBundleVersion"]
    ET.SubElement(item, sparkle("shortVersionString")).text = version
    ET.SubElement(item, sparkle("minimumSystemVersion")).text = info["LSMinimumSystemVersion"]
    enclosure = ET.SubElement(
        item,
        "enclosure",
        {
            "url": archive_url(release_tag, archive.name, info["SUFeedURL"]),
            "length": str(archive.stat().st_size),
            "type": "application/octet-stream",
            sparkle("edSignature"): signature,
        },
    )

    ET.indent(rss, space="  ")
    outfile.parent.mkdir(parents=True, exist_ok=True)
    ET.ElementTree(rss).write(outfile, encoding="utf-8", xml_declaration=True)
    signer.tool(outfile)
    signer.verify_feed(outfile)
    signer.verify_zip(archive, enclosure)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--sparkle-dir", required=True, type=Path, help="Sparkle distribution directory")
    parser.add_argument("--info", required=True, type=Path, help="Candidate app Info.plist")
    parser.add_argument("--zip", required=True, type=Path, help="Universal release ZIP archive")
    parser.add_argument("--output", required=True, type=Path, help="Output appcast.xml path")
    parser.add_argument("--public-key", required=True, help="Expected base64 EdDSA public key")
    parser.add_argument("--feed-url", default=PRODUCTION_FEED, help="Expected SUFeedURL (defaults to production)")
    parser.add_argument("--tag", default=None, help="Git release tag (defaults to v<CFBundleShortVersionString>)")
    parser.add_argument("--notes", type=Path, default=None, help="Optional release notes text file")
    parser.add_argument("--account", default="t3quota", help="Sparkle Keychain account name")
    parser.add_argument("--key-file", type=Path, default=None, help="Private key seed file (for CI or tests)")
    args = parser.parse_args()

    url = urlsplit(args.feed_url)
    if url.scheme != "https" or not url.hostname or url.username or url.password or url.fragment or not url.path.endswith("/appcast.xml"):
        parser.error("Feed URL must be an HTTPS URL ending in /appcast.xml")
    if args.output.name != "appcast.xml":
        parser.error("Output feed must be named appcast.xml")

    signer = Signer(args.sparkle_dir, args.account, args.key_file)
    signer.verify_key(args.public_key)
    info = validate_candidate(args.info, args.feed_url, args.public_key)
    notes = args.notes.read_text(encoding="utf-8") if args.notes else "See the release on GitHub for details."
    render_feed(info, args.zip, args.output, notes, signer, tag=args.tag)
    print(f"Verified signed appcast and ZIP for v{info['CFBundleShortVersionString']} (build {info['CFBundleVersion']})")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, ET.ParseError, subprocess.CalledProcessError) as error:
        print(error, file=sys.stderr)
        if isinstance(error, subprocess.CalledProcessError) and error.stderr:
            print(error.stderr.strip(), file=sys.stderr)
        sys.exit(1)
