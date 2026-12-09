"""Make or restore a consistent local SQLite snapshot with integrity verification."""
import argparse
import sqlite3
from contextlib import closing
from pathlib import Path


def copy_database(source: Path, destination: Path):
    if not source.is_file():
        raise ValueError("The source database must exist.")
    if destination.exists():
        raise ValueError("Choose an unused destination.")
    with closing(sqlite3.connect(source.resolve().as_uri() + "?mode=ro", uri=True)) as origin:
        if origin.execute("PRAGMA integrity_check").fetchall() != [("ok",)]:
            raise ValueError("Source database failed integrity check.")
        with destination.open("xb"):
            pass
        try:
            with closing(sqlite3.connect(destination)) as backup:
                origin.backup(backup)
                if backup.execute("PRAGMA integrity_check").fetchall() != [("ok",)]:
                    raise ValueError("Destination database failed integrity check.")
        except Exception:
            destination.unlink(missing_ok=True)
            raise


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("destination", type=Path)
    arguments = parser.parse_args()
    copy_database(arguments.source, arguments.destination)
    print(f"Verified SQLite snapshot written to {arguments.destination}.")
