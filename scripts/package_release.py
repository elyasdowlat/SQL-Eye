#!/usr/bin/env python3
"""Package one self-contained SQL-Eye executable as a local plugin ZIP."""

from __future__ import annotations

import argparse
import json
import os
import shutil
import stat
import zipfile
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--rid", required=True)
    parser.add_argument("--publish-dir", required=True, type=Path)
    parser.add_argument("--output-dir", required=True, type=Path)
    parser.add_argument("--version", required=True)
    args = parser.parse_args()

    is_windows = args.rid.startswith("win-")
    executable_name = "SQL-Eye.exe" if is_windows else "SQL-Eye"
    published_executable = args.publish_dir / ("SqlEye.Server.exe" if is_windows else "SqlEye.Server")
    if not published_executable.is_file():
        raise SystemExit(f"Published executable not found for {args.rid}.")

    package_root = args.output_dir / f"SQL-Eye-{args.rid}"
    if package_root.exists():
        shutil.rmtree(package_root)
    server_dir = package_root / "server"
    skill_dir = package_root / "skills" / "sql-eye"
    server_dir.mkdir(parents=True)
    skill_dir.mkdir(parents=True)

    executable_path = server_dir / executable_name
    shutil.copy2(published_executable, executable_path)
    if not is_windows:
        executable_path.chmod(executable_path.stat().st_mode | stat.S_IXUSR | stat.S_IXGRP | stat.S_IXOTH)
        launcher = server_dir / "run.sh"
        launcher.write_text(
            "#!/bin/sh\n"
            "set -eu\n"
            'server_dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)\n'
            'chmod u+x "$server_dir/SQL-Eye"\n'
            'exec "$server_dir/SQL-Eye"\n',
            encoding="utf-8",
        )
        launcher.chmod(0o755)

    shutil.copy2(ROOT / "skills" / "sql-eye" / "SKILL.md", skill_dir / "SKILL.md")
    for filename in ("README.md", "LICENSE", "SECURITY.md"):
        shutil.copy2(ROOT / filename, package_root / filename)

    plugin = json.loads((ROOT / "plugin.json").read_text(encoding="utf-8"))
    plugin["version"] = args.version.removeprefix("v")
    (package_root / "plugin.json").write_text(json.dumps(plugin, indent=2) + "\n", encoding="utf-8")

    server_command = (
        f"${{PLUGIN_ROOT}}/server/{executable_name}"
        if is_windows
        else "sh"
    )
    server_args = [] if is_windows else ["${PLUGIN_ROOT}/server/run.sh"]
    mcp = {
        "$schema": "https://agent-plugins.org/schemas/1.0.0/mcp.schema.json",
        "mcpServers": {
            "sql-eye": {
                "type": "stdio",
                "command": server_command,
                "args": server_args,
                "cwd": "${PLUGIN_ROOT}",
            }
        },
    }
    (package_root / "mcp.json").write_text(json.dumps(mcp, indent=2) + "\n", encoding="utf-8")

    archive_path = args.output_dir / f"SQL-Eye-{args.version.removeprefix('v')}-{args.rid}.zip"
    archive_path.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(archive_path, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for path in sorted(package_root.rglob("*")):
            if not path.is_file():
                continue
            relative = path.relative_to(package_root)
            info = zipfile.ZipInfo(f"{package_root.name}/{relative.as_posix()}")
            info.compress_type = zipfile.ZIP_DEFLATED
            mode = path.stat().st_mode
            info.external_attr = (stat.S_IFREG | stat.S_IMODE(mode)) << 16
            archive.writestr(info, path.read_bytes())

    print(archive_path)


if __name__ == "__main__":
    main()
