"""Count EML samples without writing their contents to disk."""

import argparse
from collections import Counter
from email import policy
from email.parser import BytesParser
from hashlib import sha256
import io
import json
from pathlib import Path
import re
from zipfile import ZipFile

LIMIT = 48 * 1024 * 1024
REPLY = re.compile(r"^(?:re|fw|fwd|回复|转发)\s*[:：]", re.I)


def sources(path, depth=0):
    if path.is_dir():
        for child in sorted(path.rglob("*")):
            if child.is_file() and child.suffix.lower() in {".eml", ".zip"}:
                yield from sources(child)
    elif path.suffix.lower() == ".eml":
        if path.stat().st_size <= LIMIT:
            yield path.read_bytes()
    elif path.suffix.lower() == ".zip":
        yield from archive_emails(path, depth)


def archive_emails(stream, depth):
    with ZipFile(stream) as archive:
        for entry in archive.infolist():
            if entry.is_dir() or entry.file_size > LIMIT:
                continue
            suffix = Path(entry.filename).suffix.lower()
            if suffix == ".eml":
                yield archive.read(entry)
            elif suffix == ".zip" and depth < 3:
                yield from archive_emails(io.BytesIO(archive.read(entry)), depth + 1)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("path", type=Path, nargs="+")
    args = parser.parse_args()
    counts = Counter()
    attachments = Counter()
    seen = set()
    for path in args.path:
        for raw in sources(path):
            counts["eml_instances"] += 1
            fingerprint = sha256(raw).digest()
            if fingerprint in seen:
                counts["duplicates"] += 1
                continue
            seen.add(fingerprint)
            counts["unique_eml"] += 1
            mail = BytesParser(policy=policy.default).parsebytes(raw)
            if REPLY.match(str(mail.get("Subject", ""))):
                counts["reply_or_forward"] += 1
            for part in mail.iter_attachments():
                attachments[Path(part.get_filename() or "").suffix.lower() or part.get_content_type()] += 1
    print(json.dumps({"counts": counts, "attachment_types": attachments}, indent=2, ensure_ascii=False))


if __name__ == "__main__":
    main()
