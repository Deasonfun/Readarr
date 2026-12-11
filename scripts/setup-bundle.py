#!/usr/bin/env python3
"""Create private local Compose secrets without replacing existing data."""
import os
from pathlib import Path
import secrets


def main():
    root = Path(__file__).resolve().parents[1]
    directory = root / ".bundle"
    directory.mkdir(mode=0o700, exist_ok=True)
    directory.chmod(0o700)
    password = directory / "metadata-db-password"
    try:
        fd = os.open(password, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o644)
    except FileExistsError:
        if not password.is_file() or not password.read_text().strip():
            raise SystemExit("Existing metadata-db-password is not a usable file; refusing to replace it.")
        print("Kept the existing metadata database password.")
    else:
        with os.fdopen(fd, "w") as stream:
            stream.write(secrets.token_hex(32) + "\n")
        print("Generated a metadata database password in private .bundle/ storage.")
    print("Start companions: docker compose up -d --build --wait")
    print("Start the full stack: docker compose --profile app up -d --build --wait")
    print("Never delete .bundle/ while retaining the metadata database volume.")


if __name__ == "__main__":
    main()
